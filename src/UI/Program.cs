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
            string locationNote = ChangeStore.RunningFromProtectedLocation() ? "" :
                "\n注意：当前正从便携或用户可写目录运行。如需管理员目录保护，请使用安装版部署至 Program Files。";
            return MessageBox.Show((restore ? "确认恢复此快照？" : "确认执行以下更改？") +
                "\n\n" + item.Diff.Describe(safeName ?? "未知", restore) + "\n计划  " + item.Diff.Plan +
                "\n差异指纹  " + (restore ? item.Fingerprint : item.Diff.Fingerprint).Substring(0, 20) +
                "\n快照  " + item.Id + "\n备份 SHA-256  " + item.BackupHash + locationNote +
                "\n\n" + (item.Interrupted ? (item.Diff.Device ? "若已恢复原值，仅核对并完成恢复记录。" :
                    "已是原值时不会重写设置。若上次恢复中断，将重新激活当前计划。") :
                    "请与普通窗口的差异逐项核对。任何不一致都应取消。"),
                "PowerDesk · 管理员复核", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) == MessageBoxResult.Yes;
        }
    }

    internal sealed partial class MainShell
    {
        private readonly IMachineProbe probe;
        private readonly DispatcherTimer timer = new DispatcherTimer();
        private readonly RadioButton[] pages;
        internal readonly Window Window;
        private MachineCapabilities machine = MachineCapabilities.Pending();
        private readonly CapacityChart chart = new CapacityChart();
        private BatteryInfo[] live = new BatteryInfo[0], packs = new BatteryInfo[0];
        private BatteryReport report;
        private DateTime? collected;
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
                if (authorizing) { e.Cancel = true; notice = "请先完成或取消授权。"; ShowPage(); }
            };
            Window.Closed += delegate
            {
                closed = true;
                timer.Stop();
                lifetime.Cancel();
                CancelReview();
                TryShutdown();
            };
            Set("Updated", "正在读取");
            Refresh();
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
            Set("Updated", DateTime.Now.ToString("HH:mm:ss") + " 更新");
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
                else error = result.Message;
            }
            catch (Exception) { if (version == generation) error = "电池报告采集失败，请重试"; }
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
            Set("Source", !ac.HasValue ? "供电未知" : ac.Value ? "交流电源" :
                machine.HasBattery == true ? "电池供电" : "未接入交流电源");
            Set("Privilege", machine.Privilege);
            Set("Device", machine.MachineType);
            Set("Standby", "现代待机 · " + (!machine.SupportsModernStandby.HasValue ? "未知" :
                machine.SupportsModernStandby.Value ? "支持" : "不支持"));
            string plan = machine.ActivePlan == null ? "未知" : Redactor.SafeText(machine.ActivePlan.Name);
            Set("Scheme", plan);
            Set("ActivePlan", plan);
            Find<TextBlock>("Scheme").ToolTip = Find<TextBlock>("ActivePlan").ToolTip = plan;

            packs = BatteryInfo.Combine(machine.HasBattery, live, report);
            ComboBox selector = Find<ComboBox>("Packs");
            if (selector.Items.Count != packs.Length)
            {
                selector.Items.Clear();
                for (int i = 0; i < packs.Length; ++i) selector.Items.Add("电池 " + (i + 1));
                if (packs.Length > 0) selector.SelectedIndex = 0;
            }
            selector.Visibility = packs.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
            ShowPack();
            BatteryReport visible = absent ? null : report;
            int count = visible == null ? 0 : visible.History.Count;
            Set("TrendSummary", (packs.Length > 1 ? "整机 · " : "") + "近 30 天  ·  按区间起始日  ·  " + count + " 个采样点");
            chart.Display(visible == null ? null : visible.History, absent ? "未检测到电池" :
                collecting ? "正在采集容量历史…" : "暂无满充容量记录");
            ShowDays(visible, absent);

            Button collect = Find<Button>("Collect");
            collect.IsEnabled = !absent && !collecting;
            collect.Content = collecting ? "采集中…" : "重新采集电池报告";
            string stamp = collected.HasValue ? "采集于 " + collected.Value.ToString("MM-dd HH:mm:ss") : "尚未采集";
            Set("ReportStatus", absent ? "未检测到系统电池，无需采集报告" : collecting ? "正在采集电池报告…" :
                error == null ? stamp : Redactor.SafeText(error) + (collected.HasValue ? " · 上次" + stamp : ""));
            ShowPage();
        }

        private void ShowPack()
        {
            int index = Find<ComboBox>("Packs").SelectedIndex;
            BatteryInfo pack = index < 0 || index >= packs.Length ? new BatteryInfo() : packs[index];
            bool absent = machine.HasBattery == false;
            string identity = (pack.Name == null ? "电池名称未知" : Redactor.SafeText(pack.Name)) +
                "  ·  " + (pack.Manufacturer == null ? "厂商未知" : Redactor.SafeText(pack.Manufacturer));
            Set("Battery", absent ? "未检测到系统电池" : identity);
            int? percent = packs.Length > 1 ? pack.Percent : machine.Battery.Percent ?? pack.Percent;
            Set("Highlight", absent ? "无电池" : percent.HasValue ? percent + "%" : "未知");
            string unknown = absent || pack.RelativeCapacity ? "不支持" : "未知";
            string direction = pack.PowerMW > 0 ? "充电 " : pack.PowerMW < 0 ? "放电 " : "实时功率 ";
            Set("Description", pack.PowerMW.HasValue ? direction + Math.Abs(pack.PowerMW.Value) + " mW" : "功率" + unknown);
            Set("Health", pack.HealthPercent.HasValue ? pack.HealthPercent.Value.ToString("0.#") + "%" : unknown);
            Set("Capacity", pack.FullChargeCapacityMWh.HasValue || pack.DesignCapacityMWh.HasValue ?
                (pack.FullChargeCapacityMWh.HasValue ? pack.FullChargeCapacityMWh.ToString() : "未知") + " / " +
                (pack.DesignCapacityMWh.HasValue ? pack.DesignCapacityMWh.ToString() : "未知") + " mWh" : "满充 / 设计容量" + unknown);
            Find<TextBlock>("Capacity").ToolTip = "满充容量 / 设计容量";
            Set("Cycles", absent ? "不支持" : pack.CycleCount.HasValue ? pack.CycleCount.ToString() : "未知");
            Find<TextBlock>("Cycles").ToolTip = "未提供有效计数或驱动返回 0 时显示未知";
            Set("Voltage", pack.VoltageMV.HasValue ? "电压 " + pack.VoltageMV + " mV" : absent ? "电压不支持" : "电压未知");
        }

        private void ShowDays(BatteryReport data, bool absent)
        {
            int count = data == null ? 0 : data.Usage.Count;
            Find<UniformGrid>("DayRows").Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
            Set("NoUsage", count > 0 ? "" : absent ? "此设备无电池使用记录" : "暂无每日使用记录");
            for (int i = 0; i < 3; ++i)
            {
                DailyUsage day = i >= count ? null : data.Usage[count - 1 - i];
                Set("Day" + i, day == null ? "" : day.Date.ToString("MM月dd日"));
                Set("Duration" + i, day == null ? "" : !day.ActiveOnBattery.HasValue ? "时长未知" :
                    string.Format("{0} 小时 {1} 分钟", (int)day.ActiveOnBattery.Value.TotalHours, day.ActiveOnBattery.Value.Minutes));
                Set("Energy" + i, day == null ? "" : !day.DischargeMWh.HasValue ? "耗电未知" :
                    day.DischargeMWh.Value.ToString("N0") + " mWh");
            }
        }
    }
}
