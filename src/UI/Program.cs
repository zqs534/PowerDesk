using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Controls.Primitives;
using System.Threading.Tasks;
using System.Threading;
using PowerDesk.Parsers;
using PowerDesk.Safety;
using System.Windows.Threading;
using PowerDesk.Core;
using PowerDesk.Elevation;
using PowerDesk.Interop;

namespace PowerDesk.UI
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Strings.Initialize();
            if (args.Length != 0) return ElevationBroker.Handle(args, Confirm);
            // Keep the dispatcher alive after the last window closes until an
            // in-flight battery report has released its process and scratch files.
            Application app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            MainShell shell = new MainShell(new WindowsPowerProbe());
            return app.Run(shell.Window);
        }

        private static bool Confirm(ChangeRecord item, string name, bool restore)
        {
            string safeName = item.Diff.Device ? Redactor.HardwareLabel(name) : null;
            if (item.Diff.Device && (string.IsNullOrEmpty(name) || safeName != name)) return false;
            string locationNote = ChangeStore.RunningFromProtectedLocation() ? "" : Strings.Get("Confirm.PortableNote");
            return MessageBox.Show(Strings.Get(restore ? "Confirm.RestoreHeading" : "Confirm.ApplyHeading") +
                "\n\n" + item.Diff.Describe(safeName ?? Strings.Get("Common.Unknown"), restore) +
                Strings.Format("Confirm.Plan", item.Diff.Plan) +
                Strings.Format("Confirm.Fingerprint", (restore ? item.Fingerprint : item.Diff.Fingerprint).Substring(0, 20)) +
                Strings.Format("Confirm.Snapshot", item.Id) +
                Strings.Format("Confirm.BackupHash", item.BackupHash) + locationNote +
                "\n\n" + (item.Interrupted ? Strings.Get(item.Diff.Device ? "Confirm.InterruptedDevice" : "Confirm.InterruptedSetting") :
                    Strings.Get("Confirm.Normal")),
                Strings.Get("Confirm.Title"), MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) == MessageBoxResult.Yes;
        }
    }

    internal sealed partial class MainShell
    {
        private readonly IMachineProbe probe;
        private readonly DispatcherTimer timer = new DispatcherTimer();
        private readonly RadioButton[] pages;
        internal readonly Window Window;
        internal bool PersistLanguage = true;
        private MachineCapabilities machine = MachineCapabilities.Pending();
        private readonly CapacityChart chart = new CapacityChart();
        private BatteryInfo[] live = new BatteryInfo[0], packs = new BatteryInfo[0];
        private BatteryReport report;
        private DateTime? collected, probedAt;
        private string error;
        private bool reading, collecting, closed, attempted, probing, stopped, refreshQueued;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private int generation;

        internal MainShell(IMachineProbe probe)
        {
            this.probe = probe;
            using (Stream stream = typeof(MainShell).Assembly.GetManifestResourceStream("PowerDesk.MainWindow.xaml"))
                Window = (Window)XamlReader.Load(stream);
            pages = new RadioButton[] { Find<RadioButton>("Overview"), Find<RadioButton>("Sleep"),
                Find<RadioButton>("Wake"), Find<RadioButton>("Policy") };
            foreach (RadioButton page in pages) page.Checked += delegate { CancelReview(); Refresh(); };
            Find<Button>("Refresh").Click += delegate { failed = false; notice = null; Refresh(); InspectAsync(); };
            Find<Button>("LanguageToggle").Click += delegate
            {
                SetLanguage(Strings.Current == AppLanguage.ZhCn ? AppLanguage.EnUs : AppLanguage.ZhCn, PersistLanguage);
            };
            WireActions();
            Find<Grid>("Plot").Children.Add(chart);
            Find<Button>("Collect").Click += delegate { CollectAsync(); };
            Find<ComboBox>("Packs").SelectionChanged += delegate { ShowPack(); };
            timer.Interval = TimeSpan.FromSeconds(5);
            timer.Tick += delegate { Refresh(); };
            Window.Loaded += delegate { timer.Start(); Refresh(); InspectAsync(); };
            Window.Activated += delegate { Refresh(); };
            Window.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e)
            {
                if (authorizing) { e.Cancel = true; notice = "Review.ClosingWhileAuthorizing"; ShowPage(); }
            };
            Window.PreviewKeyDown += delegate(object sender, System.Windows.Input.KeyEventArgs e)
            {
                if (HandleKey(e.Key, System.Windows.Input.Keyboard.Modifiers)) e.Handled = true;
            };
            Window.Closed += delegate
            {
                closed = true;
                timer.Stop();
                lifetime.Cancel();
                CancelReview();
                TryShutdown();
            };
            Set("Updated", Strings.Get("Common.Reading"));
            ApplyLanguage();
        }

        internal bool HandleKey(System.Windows.Input.Key key, System.Windows.Input.ModifierKeys modifiers)
        {
            bool dropDownOpen = Find<ComboBox>("Packs").IsDropDownOpen ||
                Find<ComboBox>("Plans").IsDropDownOpen ||
                Find<ComboBox>("Presets").IsDropDownOpen;
            return HandleKeyCore(key, modifiers, dropDownOpen);
        }

        internal bool HandleKeyCore(System.Windows.Input.Key key, System.Windows.Input.ModifierKeys modifiers, bool dropDownOpen)
        {
            if (authorizing || dropDownOpen) return false;
            if (key == System.Windows.Input.Key.F5 &&
                modifiers == System.Windows.Input.ModifierKeys.None &&
                Find<Button>("Refresh").IsEnabled)
            {
                failed = false; notice = null; Refresh(); InspectAsync();
                return true;
            }
            if (key == System.Windows.Input.Key.Escape &&
                modifiers == System.Windows.Input.ModifierKeys.None &&
                review != null)
            {
                CancelReview(); Refresh();
                return true;
            }
            if (modifiers == System.Windows.Input.ModifierKeys.Control)
            {
                int target = -1;
                switch (key)
                {
                    case System.Windows.Input.Key.D1:
                    case System.Windows.Input.Key.NumPad1: target = 0; break;
                    case System.Windows.Input.Key.D2:
                    case System.Windows.Input.Key.NumPad2: target = 1; break;
                    case System.Windows.Input.Key.D3:
                    case System.Windows.Input.Key.NumPad3: target = 2; break;
                    case System.Windows.Input.Key.D4:
                    case System.Windows.Input.Key.NumPad4: target = 3; break;
                }
                if (target >= 0 && target < pages.Length && pages[target].IsEnabled)
                {
                    pages[target].IsChecked = true;
                    return true;
                }
            }
            return false;
        }

        internal void SetLanguage(AppLanguage language, bool persist)
        {
            Strings.SetLanguage(language, persist);
            if (!closed) ApplyLanguage();
        }

        private void ApplyLanguage()
        {
            string version = typeof(MainShell).Assembly.GetName().Version.ToString(3);
            Window.Title = Strings.Get("App.Title");
            Set("BrandSubtitle", Strings.Get("App.BrandSubtitle"));
            Set("FooterVersion", Strings.Format("App.FooterVersion", version));
            Button toggle = Find<Button>("LanguageToggle");
            toggle.Content = Strings.Get("App.LangToggle");
            toggle.ToolTip = Strings.Get("App.LangToggleTooltip");
            Find<Button>("Refresh").ToolTip = Strings.Get("Common.RefreshTooltip");
            System.Windows.Automation.AutomationProperties.SetName(Find<Button>("Refresh"), Strings.Get("Common.Refresh"));

            string[] navKeys = { "Nav.Overview", "Nav.Sleep", "Nav.Wake", "Nav.Policy" };
            string[] navTextNames = { "NavOverviewText", "NavSleepText", "NavWakeText", "NavPolicyText" };
            string[] navTooltips = { "Nav.OverviewTooltip", "Nav.SleepTooltip", "Nav.WakeTooltip", "Nav.PolicyTooltip" };
            for (int i = 0; i < pages.Length; ++i)
            {
                string label = Strings.Get(navKeys[i]);
                Set(navTextNames[i], label);
                System.Windows.Automation.AutomationProperties.SetName(pages[i], label);
                pages[i].ToolTip = Strings.Get(navTooltips[i]);
            }

            Set("TrendTitle", Strings.Get("Overview.TrendTitle"));
            Set("UsageTitle", Strings.Get("Overview.UsageTitle"));
            Set("UsageSubtitle", Strings.Get("Overview.UsageSubtitle"));
            Set("TimelineTitle", Strings.Get("Sleep.TimelineTitle"));
            Set("TopTitle", Strings.Get("Sleep.TopTitle"));
            Find<TextBlock>("TopTitle").ToolTip = Strings.Get("Sleep.TopTooltip");
            Set("RequestTitle", Strings.Get("Wake.RequestsTitle"));
            Set("DevicesTitle", Strings.Get("Wake.DevicesTitle"));
            Set("PlanTitle", Strings.Get("Policy.PlanTitle"));
            Set("PresetTitle", Strings.Get("Policy.PresetTitle"));
            Set("HistoryTitle", Strings.Get("Policy.HistoryTitle"));
            Set("ReviewHint", Strings.Get("Review.Hint"));
            Set("StatusPrivilegeLabel", Strings.Get("Status.PrivilegeLabel"));
            Set("StatusDeviceLabel", Strings.Get("Status.DeviceLabel"));
            Set("StatusPlanLabel", Strings.Get("Status.PlanLabel"));
            Find<TextBlock>("Device").ToolTip = Strings.Get("Status.DeviceTooltip");

            System.Windows.Automation.AutomationProperties.SetName(Find<ComboBox>("Packs"), Strings.Get("Overview.PackSelector"));
            System.Windows.Automation.AutomationProperties.SetName(Find<ListBox>("Timeline"), Strings.Get("Sleep.TimelineName"));
            System.Windows.Automation.AutomationProperties.SetName(Find<ListBox>("Offenders"), Strings.Get("Sleep.OffendersName"));
            System.Windows.Automation.AutomationProperties.SetName(Find<ListBox>("Events"), Strings.Get("Sleep.EventsName"));
            System.Windows.Automation.AutomationProperties.SetName(Find<ListBox>("Requests"), Strings.Get("Wake.RequestsName"));
            System.Windows.Automation.AutomationProperties.SetName(Find<ListBox>("Devices"), Strings.Get("Wake.DevicesName"));
            System.Windows.Automation.AutomationProperties.SetName(Find<ComboBox>("Plans"), Strings.Get("Policy.PlansName"));
            System.Windows.Automation.AutomationProperties.SetName(Find<ComboBox>("Presets"), Strings.Get("Policy.PresetsName"));
            System.Windows.Automation.AutomationProperties.SetName(Find<ListBox>("History"), Strings.Get("Policy.HistoryName"));

            Find<Button>("DisableWake").Content = Strings.Get("Wake.DisableButton");
            Find<Button>("EnableWake").Content = Strings.Get("Wake.EnableButton");
            Find<Button>("CopySummary").Content = Strings.Get("Sleep.CopyButton");
            Find<Button>("CopySummary").ToolTip = Strings.Get("Sleep.CopyTooltip");
            Find<Button>("Preview").Content = Strings.Get("Policy.PreviewButton");
            Find<Button>("Rollback").Content = Strings.Get("Policy.RollbackButton");
            Find<Button>("Cancel").Content = Strings.Get("Review.Cancel");

            ComboBox packSelector = Find<ComboBox>("Packs");
            int packIndex = packSelector.SelectedIndex;
            if (packSelector.Items.Count > 0)
            {
                packSelector.Items.Clear();
                for (int i = 0; i < packs.Length; ++i) packSelector.Items.Add(Strings.Format("Overview.PackItem", i + 1));
                if (packIndex >= 0 && packIndex < packSelector.Items.Count) packSelector.SelectedIndex = packIndex;
            }

            if (review != null) RenderReview();
            RebuildLists(true);
            chart.ToolTip = null;
            Render();
            Controls();
        }

        private T Find<T>(string name) where T : FrameworkElement { return (T)Window.FindName(name); }
        private void Set(string name, string value) { Find<TextBlock>(name).Text = value; }

        private async void Refresh()
        {
            if (closed) return;
            if (Window.IsLoaded)
            {
                // Switching tabs should not wait for a native plan query.
                Render();
                await RefreshProbeAsync();
            }
            else
            {
                // Only a loaded window starts work. The first layout and
                // offscreen previews never block on a native machine query.
                Render();
                Controls();
            }
        }

        internal async Task RefreshProbeAsync()
        {
            if (closed) return;
            if (probing) { refreshQueued = true; return; }
            probing = true;
            try
            {
                do
                {
                    refreshQueued = false;
                    MachineCapabilities next = await Task.Run(() => MachineCapabilities.Detect(probe));
                    if (!closed) ApplyMachine(next);
                } while (!closed && refreshQueued);
            }
            finally { probing = false; TryShutdown(); }
        }

        private void ApplyMachine(MachineCapabilities next)
        {
            bool? old = machine == null ? null : machine.HasBattery;
            machine = next;
            if (old != machine.HasBattery)
            {
                generation++;
                live = new BatteryInfo[0];
                report = null;
                collected = null;
                error = null;
                attempted = false;
            }
            probedAt = DateTime.Now;
            Render();
            Controls();
            if (!Window.IsLoaded || machine.HasBattery == false) return;
            ReadAsync();
            if (!attempted && machine.HasBattery == true) CollectAsync();
        }

        private async void ReadAsync()
        {
            if (reading) return;
            reading = true;
            int version = generation;
            bool? present = machine.HasBattery;
            try
            {
                OperationResult<BatteryInfo[]> result = await Task.Run(() => new WmiBatteryProbe().Read(present, lifetime.Token));
                if (!closed && version == generation) live = result.Success ? result.Value : new BatteryInfo[0];
            }
            catch (Exception) { if (!closed && version == generation) live = new BatteryInfo[0]; }
            finally
            {
                reading = false;
                if (!closed) Render();
                TryShutdown();
            }
        }

        private async void CollectAsync()
        {
            if (collecting || machine.HasBattery == false) return;
            collecting = attempted = true;
            int version = generation;
            Render();
            try
            {
                OperationResult<BatteryReport> result = await Task.Run(() =>
                    new ProcessRunner(Path.GetTempPath(), lifetime.Token).CollectBatteryReport(new BatteryReportParser()));
                if (version != generation || closed) return;
                if (result.Success)
                {
                    report = result.Value;
                    collected = DateTime.Now;
                    error = null;
                }
                else error = result.Error == ErrorCode.Timeout ? "Error.BatteryTimeout" :
                    result.Error == ErrorCode.InvalidInput ? "Error.BatteryInvalid" :
                    result.Error == ErrorCode.OutputLimit ? "Error.BatteryTooLarge" : "Overview.ReportFailed";
            }
            catch (Exception) { if (version == generation) error = "Overview.ReportFailed"; }
            finally
            {
                collecting = false;
                if (closed) TryShutdown();
                else if (!closed) Render();
            }
        }

        private void ShowPage()
        {
            int index = Array.FindIndex(pages, page => page.IsChecked == true);
            if (index < 0) return;
            string title = System.Windows.Automation.AutomationProperties.GetName(pages[index]);
            Set("Heading", title);
            Find<Border>("TrendPanel").Visibility = Find<Border>("UsagePanel").Visibility =
                index == 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (string page in new[] { "Sleep", "Wake", "Policy" })
                Find<Grid>(page + "Page").Visibility = Find<RadioButton>(page).IsChecked == true && review == null ?
                    Visibility.Visible : Visibility.Collapsed;
            ShowMetrics(index);
        }

        private void Render()
        {
            bool absent = machine.HasBattery == false;
            bool? ac = machine.Battery.OnAc;
            Set("Source", !ac.HasValue ? Strings.Get("Source.Unknown") : ac.Value ? Strings.Get("Source.Ac") :
                machine.HasBattery == true ? Strings.Get("Source.Battery") : Strings.Get("Source.NoAc"));
            Set("Privilege", Strings.Get(machine.IsAdministrator.HasValue ?
                (machine.IsAdministrator.Value ? "Privilege.Admin" : "Privilege.Standard") : "Privilege.Unknown"));
            Set("Device", Strings.Get(machine.HasBattery.HasValue ?
                (machine.HasBattery.Value ? "Device.Laptop" : "Device.Desktop") : "Device.Unknown"));
            Set("Standby", Strings.Format("Overview.StandbyPrefix", Strings.Get(!machine.SupportsModernStandby.HasValue ?
                "Common.Unknown" : machine.SupportsModernStandby.Value ? "Overview.StandbyYes" : "Overview.StandbyNo")));
            string plan = machine.ActivePlan == null ? Strings.Get("Common.Unknown") : Redactor.SafeText(machine.ActivePlan.Name);
            Set("Scheme", plan);
            Set("ActivePlan", plan);
            Find<TextBlock>("Scheme").ToolTip = Find<TextBlock>("ActivePlan").ToolTip = plan;

            packs = BatteryInfo.Combine(machine.HasBattery, live, report);
            ComboBox selector = Find<ComboBox>("Packs");
            if (selector.Items.Count != packs.Length)
            {
                selector.Items.Clear();
                for (int i = 0; i < packs.Length; ++i) selector.Items.Add(Strings.Format("Overview.PackItem", i + 1));
                if (packs.Length > 0) selector.SelectedIndex = 0;
            }
            selector.Visibility = packs.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
            ShowPack();
            BatteryReport visible = absent ? null : report;
            int count = visible == null ? 0 : visible.History.Count;
            Set("TrendSummary", Strings.Format("Overview.TrendSummary",
                packs.Length > 1 ? Strings.Get("Overview.TrendWholeSystem") : "", count));
            chart.Display(visible == null ? null : visible.History, absent ? Strings.Get("Overview.ChartAbsent") :
                collecting ? Strings.Get("Overview.ChartLoading") : Strings.Get("Overview.ChartEmpty"));
            ShowDays(visible, absent);

            Button collect = Find<Button>("Collect");
            collect.IsEnabled = !absent && !collecting;
            collect.Content = Strings.Get(collecting ? "Overview.Collecting" : "Overview.Collect");
            string stamp = collected.HasValue ? Strings.Format("Overview.CollectedAt", collected.Value.ToString("MM-dd HH:mm:ss")) :
                Strings.Get("Overview.NotCollected");
            Set("ReportStatus", absent ? Strings.Get("Overview.ReportAbsent") : collecting ? Strings.Get("Overview.ReportCollecting") :
                error == null ? stamp : Redactor.SafeText(Strings.Get(error)) + (collected.HasValue ? " · " + stamp : ""));
            ShowPage();
        }

        private void ShowPack()
        {
            int index = Find<ComboBox>("Packs").SelectedIndex;
            BatteryInfo pack = index < 0 || index >= packs.Length ? new BatteryInfo() : packs[index];
            bool absent = machine.HasBattery == false;
            string identity = (pack.Name == null ? Strings.Get("Overview.BatteryNameUnknown") : Redactor.SafeText(pack.Name)) +
                "  ·  " + (pack.Manufacturer == null ? Strings.Get("Overview.VendorUnknown") : Redactor.SafeText(pack.Manufacturer));
            Set("Battery", absent ? Strings.Get("Overview.BatteryAbsent") : identity);
            int? percent = packs.Length > 1 ? pack.Percent : machine.Battery.Percent ?? pack.Percent;
            Set("Highlight", absent ? Strings.Get("Overview.NoBattery") : percent.HasValue ? percent + "%" : Strings.Get("Common.Unknown"));
            string unknown = Strings.Get(absent || pack.RelativeCapacity ? "Common.Unsupported" : "Common.Unknown");
            Set("Description", pack.PowerMW.HasValue ?
                Strings.Format(pack.PowerMW > 0 ? "Overview.PowerCharging" : pack.PowerMW < 0 ?
                    "Overview.PowerDischarging" : "Overview.PowerLive", Math.Abs(pack.PowerMW.Value)) :
                Strings.Format("Overview.PowerFallback", unknown));
            Set("Health", pack.HealthPercent.HasValue ? pack.HealthPercent.Value.ToString("0.#") + "%" : unknown);
            Set("Capacity", pack.FullChargeCapacityMWh.HasValue || pack.DesignCapacityMWh.HasValue ?
                Strings.Format("Overview.CapacityPair",
                    pack.FullChargeCapacityMWh.HasValue ? pack.FullChargeCapacityMWh.ToString() : Strings.Get("Common.Unknown"),
                    pack.DesignCapacityMWh.HasValue ? pack.DesignCapacityMWh.ToString() : Strings.Get("Common.Unknown")) :
                Strings.Format("Overview.CapacityFallback", unknown));
            Find<TextBlock>("Capacity").ToolTip = Strings.Get("Overview.CapacityTooltip");
            Set("Cycles", absent ? Strings.Get("Common.Unsupported") : pack.CycleCount.HasValue ? pack.CycleCount.ToString() : Strings.Get("Common.Unknown"));
            Find<TextBlock>("Cycles").ToolTip = Strings.Get("Overview.CyclesTooltip");
            Set("Voltage", pack.VoltageMV.HasValue ? Strings.Format("Overview.VoltageValue", pack.VoltageMV) :
                Strings.Get(absent ? "Overview.VoltageUnsupported" : "Overview.VoltageUnknown"));
        }

        private void ShowDays(BatteryReport data, bool absent)
        {
            int count = data == null ? 0 : data.Usage.Count;
            Find<UniformGrid>("DayRows").Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
            Set("NoUsage", count > 0 ? "" : Strings.Get(absent ? "Overview.NoUsageAbsent" : "Overview.NoUsageEmpty"));
            for (int i = 0; i < 3; ++i)
            {
                DailyUsage day = i >= count ? null : data.Usage[count - 1 - i];
                Set("Day" + i, day == null ? "" : day.Date.ToString(Strings.Get("Overview.DayFormat"),
                    System.Globalization.CultureInfo.InvariantCulture));
                Set("Duration" + i, day == null ? "" : !day.ActiveOnBattery.HasValue ? Strings.Get("Overview.DurationUnknown") :
                    Strings.Format("Overview.DurationFormat", (int)day.ActiveOnBattery.Value.TotalHours, day.ActiveOnBattery.Value.Minutes));
                Set("Energy" + i, day == null ? "" : !day.DischargeMWh.HasValue ? Strings.Get("Overview.EnergyUnknown") :
                    day.DischargeMWh.Value.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " mWh");
            }
        }
    }
}
