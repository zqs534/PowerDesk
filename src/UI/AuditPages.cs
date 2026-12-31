using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PowerDesk.Core;
using PowerDesk.Elevation;
using PowerDesk.Interop;
using PowerDesk.Safety;

namespace PowerDesk.UI
{
    internal sealed partial class MainShell
    {
        private PowerInspection inspection;
        private SleepSession[] sessions;
        private PowerRequest[] requests;
        private ChangeRecord[] history;
        private ReviewTicket review;
        private bool inspecting, authorizing, exporting, staleReview, failed;
        private string notice;
        private DateTime? inspected, studyAt, requestsAt;
        internal Action<string> ClipboardWriter = Clipboard.SetText;
        private readonly List<PowerDiff> devices = new List<PowerDiff>();
        private readonly List<ChangeRecord> disabled = new List<ChangeRecord>();
        private PowerDiff[] options = new PowerDiff[0];

        private Button ButtonNamed(string name) { return Find<Button>(name); }
        private ListBox Rows(string name) { return Find<ListBox>(name); }
        private ComboBox Choices(string name) { return Find<ComboBox>(name); }

        private void WireActions()
        {
            Rows("Timeline").SelectionChanged += delegate { SleepDetails(); };
            Rows("Devices").SelectionChanged += delegate { Controls(); };
            Rows("History").SelectionChanged += delegate { Controls(); };
            Choices("Presets").SelectionChanged += delegate { Controls(); };
            Choices("Plans").SelectionChanged += delegate { ShowPage(); Controls(); };
            ButtonNamed("Export").Click += delegate { ExportReport(); };
            ButtonNamed("CopySummary").Click += delegate { CopySummaryReport(); };
            ButtonNamed("Study").Click += delegate { Authorize(ElevationAction.SleepStudy); };
            ButtonNamed("RequestsButton").Click += delegate { Authorize(ElevationAction.Requests); };
            ButtonNamed("Preview").Click += delegate
            {
                if (ButtonNamed("Preview").IsEnabled) Preview(options[Choices("Presets").SelectedIndex], null);
            };
            ButtonNamed("DisableWake").Click += delegate
            {
                if (ButtonNamed("DisableWake").IsEnabled) Preview(devices[Rows("Devices").SelectedIndex], null);
            };
            ButtonNamed("EnableWake").Click += delegate
            {
                if (!ButtonNamed("EnableWake").IsEnabled) return;
                ChangeRecord item = disabled[Rows("Devices").SelectedIndex];
                Preview(item.Diff, item);
            };
            ButtonNamed("Rollback").Click += delegate
            {
                if (!ButtonNamed("Rollback").IsEnabled) return;
                ChangeRecord item = history[Rows("History").SelectedIndex];
                Preview(item.Diff, item);
            };
            ButtonNamed("Cancel").Click += delegate { CancelReview(); Refresh(); };
            ButtonNamed("Approve").Click += delegate
            {
                if (review == null || !ButtonNamed("Approve").IsEnabled) return;
                Authorize(review.Restore == null ?
                    (review.Diff.Device ? ElevationAction.DisableWake : ElevationAction.ApplyPolicy) :
                    (review.Diff.Device ? ElevationAction.RestoreWake : ElevationAction.RollbackPolicy));
            };
            UpdateLists();
        }

        private void TryShutdown()
        {
            if (closed && !probing && !reading && !collecting && !inspecting && !authorizing && !exporting && !stopped)
            {
                stopped = true;
                lifetime.Dispose();
                if (Application.Current != null) Application.Current.Shutdown();
            }
        }

        private async void InspectAsync()
        {
            if (closed || inspecting || authorizing || exporting || review != null) return;
            inspecting = true;
            Controls();
            ShowPage();
            try
            {
                PowerInspection next = null;
                ChangeRecord[] records = null;
                try { next = await Task.Run(() => PowerInspection.Read(new ProcessRunner(System.IO.Path.GetTempPath(), lifetime.Token))); }
                catch (Exception) { }
                if (closed) return;
                try { records = await Task.Run(() => ChangeStore.History()); }
                catch (Exception) { }
                if (closed) return;
                // Publish a single coherent view of live state and its rollback records.
                inspection = next;
                history = records;
                inspected = next == null ? null : (DateTime?)DateTime.Now;
            }
            finally
            {
                inspecting = false;
                if (!closed) { UpdateLists(); ShowPage(); }
                TryShutdown();
            }
        }

        private bool MatchesHistory(PowerDiff diff)
        {
            var latest = history.FirstOrDefault(r => r.Restorable && SnapshotManager.SameIndex(diff, r.Diff));
            return latest == null || (latest.Diff.After == diff.Before && latest.Created < DateTime.UtcNow);
        }

        // UX preflight only. The elevated manager independently repeats the
        // checks with a fresh device inventory, original values and private journal.
        private string RecoveryProblem(ChangeRecord record)
        {
            if (record.Diff.Plan != inspection.Active.Id) return Strings.Get("Policy.RecoveryWrongPlan");
            if (history.TakeWhile(r => r.Id != record.Id).Any(r => r.Restorable &&
                SnapshotManager.SameIndex(record.Diff, r.Diff))) return Strings.Get("Policy.RecoveryNewerExists");
            PowerDiff diff = record.Diff;
            uint? current;
            if (diff.Device)
            {
                uint state;
                string name = inspection.Devices.Resolve(diff.DeviceKey, out state);
                if (name == null || Redactor.HardwareLabel(name) != name) return Strings.Get("Policy.RecoveryDeviceMissing");
                current = state;
            }
            else current = inspection.Indices(inspection.Active, diff.Preset.Setting)[diff.Preset.Ac ? 0 : 1];
            if (current == diff.After || (record.Interrupted && current == diff.Before)) return null;
            return current == diff.Before ? Strings.Get("Policy.RecoveryAlreadyOriginal") : Strings.Get("Policy.RecoveryExternalChange");
        }

        private void Controls()
        {
            bool ready = !inspecting && !authorizing && !exporting && review == null;
            bool supported = machine == null || machine.SupportsModernStandby != false;
            Set("RefreshLabel", Strings.Get(inspecting ? "Common.Loading" : "Common.Refresh"));
            ButtonNamed("Approve").Content = Strings.Get(authorizing ? "Review.Approving" : "Review.Approve");
            ButtonNamed("Study").Content = Strings.Get(!supported ? "Sleep.StudyUnsupported" : authorizing && review == null ?
                "Sleep.StudyRequesting" : "Sleep.StudyButton");
            ButtonNamed("RequestsButton").Content = Strings.Get(authorizing && review == null ?
                "Sleep.StudyRequesting" : "Wake.RequestsButton");
            ButtonNamed("Study").ToolTip = Strings.Get(supported ? "Sleep.StudyTooltip" : "Sleep.StudyUnsupportedTooltip");
            ButtonNamed("Study").IsEnabled = ready && supported;
            ButtonNamed("RequestsButton").IsEnabled = ButtonNamed("Refresh").IsEnabled = ready;
            ButtonNamed("Export").IsEnabled = ready;
            ButtonNamed("CopySummary").IsEnabled = ready;
            ButtonNamed("Export").Content = Strings.Get(exporting ? "Sleep.Exporting" : "Sleep.ExportButton");
            ButtonNamed("Cancel").IsEnabled = review != null && !authorizing;
            if (review != null && !authorizing && !staleReview && (machine == null || machine.IsAdministrator != false ||
                machine.ActivePlan == null || machine.ActivePlan.Id != review.Diff.Plan))
            {
                staleReview = true;
                notice = "Review.NoticeStale";
                ShowPage();
            }
            ButtonNamed("Approve").IsEnabled = review != null && !authorizing && !staleReview;
            foreach (RadioButton page in pages) page.IsEnabled = !authorizing;
            bool drift = machine != null && inspection != null && (machine.ActivePlan == null ||
                inspection.Active == null || machine.ActivePlan.Id != inspection.Active.Id);
            bool safe = ready && history != null && inspection != null && inspection.ListVerified && !drift &&
                machine != null && machine.IsAdministrator == false;
            bool pending = history != null && history.Any(h => h.Interrupted);
            int index = Rows("Devices").SelectedIndex;
            bool selected = safe && index >= 0 && index < devices.Count && devices[index] != null;
            string deviceProblem = selected && disabled[index] != null ? RecoveryProblem(disabled[index]) : null;
            ButtonNamed("DisableWake").IsEnabled = selected && !pending && disabled[index] == null && MatchesHistory(devices[index]);
            ButtonNamed("EnableWake").IsEnabled = selected && disabled[index] != null && deviceProblem == null &&
                (!pending || disabled[index].Interrupted);
            ToolTipService.SetShowOnDisabled(ButtonNamed("EnableWake"), true);
            ButtonNamed("EnableWake").ToolTip = deviceProblem ?? Strings.Get("Wake.EnableTooltip");
            int plan = Choices("Plans").SelectedIndex;
            bool active = safe && plan >= 0 && plan < inspection.Plans.Length && inspection.Plans[plan].Id == inspection.Active.Id;
            int preset = Choices("Presets").SelectedIndex;
            Choices("Presets").IsEnabled = active && !pending && options.Length > 0;
            bool drifted = active && preset >= 0 && preset < options.Length && !MatchesHistory(options[preset]);
            ButtonNamed("Preview").IsEnabled = active && !pending && preset >= 0 && preset < options.Length && !drifted;
            int row = Rows("History").SelectedIndex;
            bool restorable = safe && row >= 0 && row < history.Length && history[row].Restorable;
            string problem = restorable ? RecoveryProblem(history[row]) : null;
            ButtonNamed("Rollback").IsEnabled = restorable && problem == null && (!pending || history[row].Interrupted);
            ToolTipService.SetShowOnDisabled(ButtonNamed("Rollback"), true);
            ButtonNamed("Rollback").ToolTip = problem ?? Strings.Get("Policy.RollbackTooltip");
            string scope = history == null ? Strings.Get("Policy.ScopeHistoryMissing") : problem != null ? problem :
                pending ? Strings.Get("Policy.ScopePending") :
                drifted ? Strings.Get("Policy.ScopeDrifted") :
                machine != null && machine.IsAdministrator == true ? Strings.Get("Policy.ScopeAdminWindow") :
                inspection != null && (!inspection.ListVerified || drift) ? Strings.Get("Policy.ScopePlanUnverified") :
                !active && plan >= 0 ? Strings.Get("Policy.ScopeReadOnlyPlan") :
                Strings.Get("Policy.ScopeDefault");
            Set("Scope", scope);
            Find<TextBlock>("Scope").ToolTip = scope;
        }

        private void RenderReview()
        {
            if (review == null) return;
            PowerDiff diff = review.Diff;
            ChangeRecord restore = review.Restore;
            string name = DeviceName(diff);
            Set("ReviewTitle", Strings.Get(restore == null ? "Review.TitleApply" : "Review.TitleRestore"));
            Set("Diff", diff.Describe(name, restore != null));
            string trustNote = ChangeStore.RunningFromProtectedLocation() ? "" : Strings.Get("Review.PortableNote");
            Set("ReviewDetail", Strings.Format("Review.LinePlan", diff.Plan) + "\n" +
                (diff.Device ? Strings.Get("Review.LineDeviceScope") :
                Strings.Format("Review.LineSettingScope", diff.Preset.Setting.Group, diff.Preset.Setting.Setting)) +
                "\n" + (restore == null ? Strings.Get("Review.LineApplyNote") :
                Strings.Format("Review.LineSnapshot", restore.Id) + (restore.Interrupted ?
                    Strings.Get(diff.Device ? "Review.LineInterruptedDevice" : "Review.LineInterruptedSetting") : "")) +
                Strings.Format("Review.LineFingerprint", review.Digest.Substring(0, 20)) + trustNote);
        }

        private void Preview(PowerDiff diff, ChangeRecord restore)
        {
            if (inspecting || authorizing || exporting || review != null || machine.IsAdministrator != false) return;
            try
            {
                string name = DeviceName(diff);
                if (diff.Device && (name == null || Redactor.HardwareLabel(name) != name)) throw new InvalidOperationException();
                review = new ReviewTicket(diff, restore);
                RenderReview();
                Find<Border>("Review").Visibility = Visibility.Visible;
                notice = "Review.NoticeNotWritten";
                ShowPage();
                Controls();
            }
            catch (Exception) { CancelReview(); failed = true; notice = "Review.NoticeVerifyFailed"; ShowPage(); }
        }

        private void CancelReview()
        {
            if (review == null) return;
            review.Dispose();
            review = null;
            staleReview = false;
            failed = false;
            notice = null;
            Find<Border>("Review").Visibility = Visibility.Collapsed;
            Controls();
        }

        private async void Authorize(ElevationAction action)
        {
            if (closed || inspecting || authorizing || exporting || staleReview) return;
            bool write = action >= ElevationAction.ApplyPolicy;
            if (write && (review == null || machine.IsAdministrator != false || machine.ActivePlan == null ||
                machine.ActivePlan.Id != review.Diff.Plan)) return;
            authorizing = true;
            notice = "Notice.Authorizing";
            Controls();
            ShowPage();
            string message;
            bool errorResult = false;
            try
            {
                string digest = write ? review.Lock() : null;
                var result = await Task.Run(() => ElevationBroker.Exchange(action, digest));
                if (!result.Success) { message = ElevationBroker.ErrorKey(result.Error); errorResult = true; }
                else if (action == ElevationAction.SleepStudy)
                {
                    sessions = result.Value.Sessions; studyAt = DateTime.Now; message = null;
                }
                else if (action == ElevationAction.Requests)
                {
                    requests = result.Value.Requests; requestsAt = DateTime.Now; message = null;
                }
                else message = review != null && review.Restore != null ? "Notice.VerifiedRestore" : "Notice.VerifiedApply";
            }
            catch (Exception) { message = "Notice.Unconfirmed"; errorResult = true; }
            authorizing = false;
            if (closed) { TryShutdown(); return; }
            CancelReview();
            failed = errorResult;
            notice = message;
            UpdateLists();
            Refresh();
            if (write) InspectAsync();
        }

        internal string BuildRedactedSummary()
        {
            Diagnostics data = new Diagnostics
            {
                Batteries = packs, Sessions = sessions, Requests = requests,
                Armed = inspection == null ? null : inspection.Devices.Armed,
                Wake = inspection == null ? null : inspection.Wake, Events = inspection == null ? null : inspection.Events
            };
            return data.Render(false, Redactor.ForCurrentUser());
        }

        private void CopySummaryReport()
        {
            if (closed || inspecting || authorizing || exporting || review != null) return;
            try
            {
                string summary = BuildRedactedSummary();
                Action<string> writer = ClipboardWriter ?? Clipboard.SetText;
                writer(summary);
                failed = false;
                notice = "Notice.CopiedSummary";
            }
            catch (Exception)
            {
                failed = true;
                notice = "Notice.CopyFailed";
            }
            if (!closed) { Controls(); ShowPage(); }
        }

        private async void ExportReport()
        {
            if (closed || inspecting || authorizing || exporting || review != null) return;
            Microsoft.Win32.SaveFileDialog dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = Strings.Get("Sleep.ExportDialogTitle"), Filter = "Markdown (*.md)|*.md|JSON (*.json)|*.json",
                FileName = "PowerDesk-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), AddExtension = true,
                OverwritePrompt = true
            };
            try
            {
                if (dialog.ShowDialog(Window) != true) return;
                await SaveReportAsync(dialog.FileName);
            }
            catch (Exception)
            {
                failed = true; notice = "Notice.ExportDialogError";
                if (!closed) ShowPage();
            }
        }

        private async Task SaveReportAsync(string path)
        {
            if (closed || inspecting || authorizing || exporting || review != null) return;
            // Capture the published arrays on the dispatcher. A later sensor
            // refresh replaces the arrays rather than changing this selection.
            Diagnostics data = new Diagnostics
            {
                Batteries = packs, Sessions = sessions, Requests = requests,
                Armed = inspection == null ? null : inspection.Devices.Armed,
                Wake = inspection == null ? null : inspection.Wake, Events = inspection == null ? null : inspection.Events
            };
            exporting = true;
            failed = false;
            notice = "Notice.Exporting";
            Controls();
            ShowPage();
            try
            {
                await Task.Yield();
                await Task.Run(() => data.Export(path, string.Equals(System.IO.Path.GetExtension(path),
                    ".json", StringComparison.OrdinalIgnoreCase)));
                failed = false;
                notice = "Notice.Exported";
            }
            catch (Exception) { failed = true; notice = "Notice.ExportFailed"; }
            finally
            {
                exporting = false;
                if (!closed) { Controls(); ShowPage(); }
                TryShutdown();
            }
        }

        private static string Count(Array data) { return data == null ? Strings.Get("Common.Unknown") : data.Length.ToString(); }
        private static string Percent(double? value) { return value.HasValue ? value.Value.ToString("0.#") + "%" : Strings.Get("Common.Unknown"); }
        private static string Duration(TimeSpan? time)
        {
            return !time.HasValue ? Strings.Get("Common.Unknown") : string.Format("{0}:{1:00}:{2:00}", (int)time.Value.TotalHours, time.Value.Minutes, time.Value.Seconds);
        }
        private static string Time(DateTimeOffset? stamp)
        {
            return stamp.HasValue ? stamp.Value.ToLocalTime().ToString("MM-dd HH:mm") : Strings.Get("Common.Unknown");
        }

        private void Metric(int index, string label, string value, string description)
        {
            Set("Label" + index, label);
            TextBlock field = Find<TextBlock>(new[] { "Highlight", "Health", "Cycles", "Scheme" }[index]);
            TextBlock caption = Find<TextBlock>(new[] { "Description", "Capacity", "Voltage", "Standby" }[index]);
            field.Text = value;
            field.ToolTip = value;
            caption.Text = description;
            caption.ToolTip = description;
        }

        private void Badge(int page)
        {
            bool pending = history != null && history.Any(h => h.Interrupted);
            bool unsupported = page == 1 && machine.SupportsModernStandby == false;
            bool needsAccess = !unsupported && ((page == 1 && sessions == null) || (page == 2 && requests == null));
            bool issue = failed || staleReview || (page > 1 && pending) || (page == 0 && error != null);
            bool unknown = (page > 0 && inspection == null) || (page == 3 && history == null) ||
                (page == 0 && !machine.HasBattery.HasValue);
            bool loading = inspecting || (page == 0 && collecting);
            string state = Strings.Get(exporting ? "Badge.Exporting" : authorizing ? "Badge.Authorizing" :
                staleReview ? "Badge.StaleReview" : review != null ? "Badge.PendingConfirm" :
                pending && page > 1 ? "Badge.PendingRecovery" : issue ? "Badge.Check" : loading ? "Badge.Loading" :
                unsupported ? "Badge.Unsupported" : unknown ? "Badge.Unknown" : needsAccess ? "Badge.NeedsAdmin" :
                page == 0 ? "Badge.Live" : page == 3 ? "Badge.ReadOnlyPreview" : "Badge.Collected");
            bool warn = issue || needsAccess || review != null || authorizing;
            bool quiet = loading || unknown || unsupported;
            Find<Border>("StateBadge").Background = (Brush)Window.FindResource(quiet ? "Subtle" : warn ? "WarningFill" : "SuccessFill");
            Find<TextBlock>("PageState").Foreground = (Brush)Window.FindResource(quiet ? "Muted" : warn ? "Warning" : "Success");
            Set("PageState", state);
            Set("Workflow", Strings.Get(pending ? "Workflow.PendingRecovery" : authorizing ? "Workflow.Authorizing" :
                review != null ? "Workflow.DryRun" : page == 0 ? "Workflow.Every5s" : "Workflow.OnDemand"));
            Find<TextBlock>("Workflow").Foreground = (Brush)Window.FindResource(pending ? "Warning" : "Success");
        }

        private void ShowMetrics(int page)
        {
            Badge(page);
            if (page == 0)
            {
                string[] labels = { Strings.Get("Overview.LabelCharge"), Strings.Get("Overview.LabelHealth"),
                    Strings.Get("Overview.LabelCycles"), Strings.Get("Overview.LabelPlan") };
                for (int i = 0; i < 4; i++)
                {
                    Set("Label" + i, labels[i]);
                    Find<TextBlock>("Label" + i).ToolTip = null;
                }
                foreach (string key in new[] { "Highlight", "Description", "Health", "Voltage", "Standby", "Battery" })
                    Find<TextBlock>(key).ToolTip = Find<TextBlock>(key).Text;
                Set("Updated", probedAt.HasValue ? Strings.Format("Common.UpdatedAt", probedAt.Value.ToString("HH:mm:ss")) :
                    Strings.Get("Common.Reading"));
                return;
            }
            Choices("Packs").Visibility = Visibility.Collapsed;
            string status = Strings.Get("Common.Unknown");
            if (page == 1)
            {
                bool s3 = machine.SupportsModernStandby == false;
                status = s3 ? Strings.Get("Sleep.StatusS3") :
                    studyAt.HasValue ? Strings.Format("Sleep.StatusCollected", studyAt.Value.ToString("HH:mm:ss")) :
                    Strings.Get("Sleep.StatusInitial");
                Metric(0, Strings.Get("Sleep.MetricSessions"),
                    s3 ? Strings.Get("Common.Unsupported") : sessions == null ? Strings.Get("Sleep.MetricSessionsPending") : Count(sessions),
                    Strings.Get(s3 ? "Sleep.MetricSessionsS3" : "Sleep.MetricSessionsDesc"));
                Metric(1, Strings.Get("Sleep.MetricHighDrain"),
                    sessions == null ? Strings.Get("Common.Unknown") : sessions.Count(s => s.HighDrain).ToString(),
                    Strings.Get("Sleep.MetricHighDrainDesc"));
                Metric(2, Strings.Get("Sleep.MetricLowDrips"),
                    sessions == null ? Strings.Get("Common.Unknown") : sessions.Count(s => s.LowDrips).ToString(),
                    Strings.Get("Sleep.MetricLowDripsDesc"));
                Metric(3, Strings.Get("Sleep.MetricEvents"),
                    inspection == null ? Strings.Get("Common.Unknown") : Count(inspection.Events),
                    Strings.Get("Sleep.MetricEventsDesc"));
            }
            else if (page == 2)
            {
                WakeHistory wake = inspection == null ? null : inspection.Wake;
                status = Strings.Format("Wake.StatusPrefix", wake == null ? Strings.Get("Common.Unknown") :
                    wake.Count == 0 ? Strings.Get("Wake.StatusEmpty") :
                    wake.Sources.Length == 0 ? Strings.Get("Wake.StatusSourceUnknown") :
                    string.Join("  ·  ", wake.Sources.Select(Redactor.Label)));
                Metric(0, Strings.Get("Wake.MetricRequests"),
                    requests == null ? Strings.Get("Wake.MetricRequestsPending") : Count(requests),
                    requestsAt.HasValue ? Strings.Format("Wake.MetricRequestsCollected", requestsAt.Value.ToString("HH:mm:ss")) :
                    Strings.Get("Wake.MetricRequestsDesc"));
                Metric(1, Strings.Get("Wake.MetricSystem"),
                    requests == null ? Strings.Get("Common.Unknown") : requests.Count(p => p.Kind == RequestKind.System).ToString(), "SYSTEM");
                Metric(2, Strings.Get("Wake.MetricDisplay"),
                    requests == null ? Strings.Get("Common.Unknown") : requests.Count(p => p.Kind == RequestKind.Display).ToString(), "DISPLAY");
                Metric(3, Strings.Get("Wake.MetricDevices"),
                    inspection == null ? Strings.Get("Common.Unknown") : Count(inspection.Devices.Armed),
                    Strings.Get("Wake.MetricDevicesDesc"));
            }
            else
            {
                int selected = Choices("Plans").SelectedIndex;
                PowerPlan plan = inspection == null || inspection.Plans == null || selected < 0 || selected >= inspection.Plans.Length ?
                    null : inspection.Plans[selected];
                status = Strings.Format("Policy.StatusActive",
                    machine.ActivePlan == null ? Strings.Get("Common.Unknown") : Redactor.Label(machine.ActivePlan.Name));
                for (int i = 0; i < PolicySetting.All.Length; i++)
                {
                    PolicySetting key = PolicySetting.All[i];
                    uint?[] values = inspection == null ? new uint?[2] : inspection.Indices(plan, key);
                    bool unavailable = key == PolicySetting.Network && machine.SupportsModernStandby == false;
                    Metric(i, key.Name, unavailable ? Strings.Get("Common.Unsupported") : key.Format(values[0]),
                        unavailable ? Strings.Get("Common.Unsupported") : Strings.Format("Policy.DcPrefix", key.Format(values[1])));
                    string shortName = key == PolicySetting.Cpu ? Strings.Get("Policy.LabelCpuShort") :
                        key == PolicySetting.Usb ? Strings.Get("Policy.LabelUsbShort") :
                        key == PolicySetting.Network ? Strings.Get("Policy.LabelNetworkShort") : key.Name;
                    Set("Label" + i, Strings.Format("Policy.LabelAcSuffix", shortName));
                    Find<TextBlock>("Label" + i).ToolTip = Strings.Format("Policy.LabelAcTooltip", key.Name);
                }
            }
            string line = notice != null ? Strings.Get(notice) : (inspecting ? Strings.Get("Notice.Inspecting") : status);
            Set("Battery", line);
            Find<TextBlock>("Battery").ToolTip = line;
            Set("Updated", inspected.HasValue ? Strings.Format("Common.ReadAt", inspected.Value.ToString("HH:mm:ss")) :
                Strings.Get("Common.NotRefreshed"));
        }

        private void AddRow(string list, string text, bool warn = false)
        {
            string label = text;
            Rows(list).Items.Add(new TextBlock
            {
                Text = label, ToolTip = label, TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = new SolidColorBrush(warn ? Color.FromRgb(174, 72, 14) : Color.FromRgb(44, 73, 87))
            });
        }

        // Fixed numeric columns keep the timeline readable when device names vary.
        // The last flexible column can ellipsize, with the entire sanitized row on hover.
        private void AddCells(string list, bool warn, int[] columns, params string[] values)
        {
            string line = string.Join("   ·   ", values);
            Grid row = new Grid { ToolTip = line, Background = Brushes.Transparent };
            System.Windows.Automation.AutomationProperties.SetName(row, line);
            for (int i = 0; i < values.Length; i++)
            {
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = columns[i] == 0 ?
                    new GridLength(1, GridUnitType.Star) : new GridLength(columns[i]) });
                TextBlock cell = new TextBlock
                {
                    Text = values[i], VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 3, 0),
                    Foreground = (Brush)Window.FindResource(warn ? "Warning" : i == 0 ? "Success" : "Muted"),
                    FontWeight = i == 0 || warn ? FontWeights.SemiBold : FontWeights.Normal
                };
                Grid.SetColumn(cell, i);
                row.Children.Add(cell);
            }
            Rows(list).Items.Add(row);
        }

        private static string LocalizeSessionType(string type)
        {
            if (string.IsNullOrWhiteSpace(type)) return Strings.Get("Common.Unknown");
            string t = type.Trim();
            if (t.Equals("Modern Standby", StringComparison.OrdinalIgnoreCase) || t == "现代待机")
                return Strings.Get("Sleep.TypeModernStandby");
            if (t.Equals("Sleep", StringComparison.OrdinalIgnoreCase) || t == "睡眠")
                return Strings.Get("Sleep.TypeSleep");
            if (t.Equals("Connected Standby", StringComparison.OrdinalIgnoreCase) ||
                t.Equals("ConnectedStandby", StringComparison.OrdinalIgnoreCase))
                return Strings.Get("Sleep.TypeConnectedStandby");
            if (t.Equals("Screen Off", StringComparison.OrdinalIgnoreCase))
                return Strings.Get("Sleep.TypeScreenOff");
            if (t.Equals("Hibernate", StringComparison.OrdinalIgnoreCase))
                return Strings.Get("Sleep.TypeHibernate");
            return Redactor.Label(t);
        }

        private static string LocalizeOffenderType(string type)
        {
            if (string.IsNullOrWhiteSpace(type)) return Strings.Get("Common.Unknown");
            string t = type.Trim();
            if (t.Equals("Device", StringComparison.OrdinalIgnoreCase) || t == "设备")
                return Strings.Get("Sleep.OffenderDevice");
            if (t.Equals("Driver", StringComparison.OrdinalIgnoreCase) || t == "驱动程序")
                return Strings.Get("Sleep.OffenderDriver");
            if (t.Equals("Process", StringComparison.OrdinalIgnoreCase) || t == "进程")
                return Strings.Get("Sleep.OffenderProcess");
            if (t.Equals("Service", StringComparison.OrdinalIgnoreCase) || t == "服务")
                return Strings.Get("Sleep.OffenderService");
            if (t.Equals("Processor", StringComparison.OrdinalIgnoreCase) || t == "处理器")
                return Strings.Get("Sleep.OffenderProcessor");
            if (t.Equals("Networking", StringComparison.OrdinalIgnoreCase) || t == "网络")
                return Strings.Get("Sleep.OffenderNetworking");
            if (t.Equals("Activator", StringComparison.OrdinalIgnoreCase) || t == "激活器")
                return Strings.Get("Sleep.OffenderActivator");
            return Redactor.Label(t);
        }

        private void SleepDetails()
        {
            int i = Rows("Timeline").SelectedIndex;
            SleepSession item = sessions != null && i >= 0 && i < sessions.Length ? sessions[i] : null;
            string hint = SleepAdvisor.Advise(item);
            Find<Border>("SleepHintPanel").Visibility = string.IsNullOrEmpty(hint) ? Visibility.Collapsed : Visibility.Visible;
            Set("SleepHint", hint ?? "");
            Find<TextBlock>("SleepHint").ToolTip = hint;
            Rows("Offenders").Items.Clear();
            Rows("Events").Items.Clear();
            if (item == null || item.Offenders.Count == 0) AddRow("Offenders", Strings.Get(item == null ? "Sleep.OffendersSelect" : "Sleep.OffendersNone"));
            else
                foreach (Offender o in item.Offenders.OrderByDescending(o => o.ActivePercent))
                    AddCells("Offenders", false, new[] { 47, 60, 0 }, Percent(o.ActivePercent), Duration(o.ActiveTime),
                        Redactor.OwnerLabel(o.Name) + "  ·  " + LocalizeOffenderType(o.Type));
            PowerEvent[] log = inspection == null ? null : inspection.Events;
            bool match = item != null && item.Start.HasValue && item.End.HasValue;
            Set("EventTitle", Strings.Get(match ? "Sleep.EventTitleMatched" : "Sleep.EventTitle"));
            if (log != null)
                foreach (PowerEvent e in log)
                    if (!match || (e.Time - item.Start.Value).TotalMinutes >= -2 && (e.Time - item.End.Value).TotalMinutes <= 2)
                        AddCells("Events", false, new[] { 85, 0, 27 }, Time(e.Time), e.Summary, e.Id.ToString());
            if (Rows("Events").Items.Count == 0) AddRow("Events", Strings.Get(log == null ? "Sleep.EventsUnavailable" : "Sleep.EventsNone"));
        }

        private string DeviceName(PowerDiff diff)
        {
            uint value;
            return !diff.Device || inspection == null ? null : inspection.Devices.Resolve(diff.DeviceKey, out value);
        }

        private static string State(ChangeRecord r)
        {
            if (r.Interrupted) return Strings.Get("Snapshot.Pending");
            if (r.State == SnapshotState.Applied) return Strings.Get("Snapshot.Applied");
            return Strings.Get(r.State == SnapshotState.RolledBack ? "Snapshot.RolledBack" : "Snapshot.NotExecuted");
        }

        private void UpdateLists() { RebuildLists(false); }

        private void RebuildLists(bool preserveSelection)
        {
            int oldTimeline = preserveSelection ? Rows("Timeline").SelectedIndex : 0;
            int oldDevice = preserveSelection ? Rows("Devices").SelectedIndex : 0;
            int oldPlan = preserveSelection ? Choices("Plans").SelectedIndex : -1;
            int oldPreset = preserveSelection ? Choices("Presets").SelectedIndex : 0;
            int oldHistory = preserveSelection ? Rows("History").SelectedIndex : -1;

            foreach (string list in new[] { "Timeline", "Devices", "Requests", "History" }) Rows(list).Items.Clear();
            if (sessions == null || sessions.Length == 0)
                AddRow("Timeline", machine != null && machine.SupportsModernStandby == false ? Strings.Get("Sleep.EmptyS3") :
                    sessions == null ? Strings.Get("Sleep.EmptyNeedStudy") : Strings.Get("Sleep.EmptyNone"));
            else
            {
                foreach (SleepSession s in sessions)
                {
                    string end = s.Start.HasValue && s.End.HasValue && s.Start.Value.LocalDateTime.Date == s.End.Value.LocalDateTime.Date ?
                        s.End.Value.ToLocalTime().ToString("HH:mm") : Time(s.End);
                    AddCells("Timeline", s.LowDrips || s.HighDrain, new[] { 154, 56, 114, 84, 0 },
                        Time(s.Start) + " → " + end, Duration(s.Duration),
                        (s.EnergyChangeMWh.HasValue ? s.EnergyChangeMWh + " mWh" : Strings.Get("Common.Unknown")) + "  " +
                        Percent(s.EnergyChangePercent), "DRIPS " + Percent(s.DripsPercent),
                        LocalizeSessionType(s.Type));
                }
                Rows("Timeline").SelectedIndex = preserveSelection && oldTimeline >= 0 && oldTimeline < sessions.Length ? oldTimeline : 0;
            }
            SleepDetails();
            if (requests == null || requests.Length == 0)
                AddRow("Requests", Strings.Get(requests == null ? "Wake.RequestsEmptyNeed" : "Wake.RequestsEmptyNone"));
            else
                foreach (PowerRequest p in requests)
                    AddCells("Requests", false, new[] { 164, 82, 0 },
                        p.Kind == RequestKind.PerformanceBoost ? "PERFBOOST" : p.Kind.ToString().ToUpperInvariant(),
                        Strings.Get(p.OwnerKind == RequestOwner.Process ? "Wake.OwnerProcess" :
                            p.OwnerKind == RequestOwner.Service ? "Wake.OwnerService" :
                            p.OwnerKind == RequestOwner.Driver ? "Wake.OwnerDriver" : "Common.Unknown"), Redactor.OwnerLabel(p.Owner));

            devices.Clear(); disabled.Clear();
            if (inspection != null && inspection.Devices.Armed != null)
            {
                var allowed = inspection.Options(true).ToDictionary(d => d.DeviceKey, StringComparer.Ordinal);
                var pendingDevices = history == null ? new Dictionary<string, ChangeRecord>(StringComparer.Ordinal) :
                    history.Where(h => h.Diff.Device && h.Interrupted)
                        .GroupBy(h => h.Diff.DeviceKey, StringComparer.Ordinal)
                        .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
                foreach (string name in inspection.Devices.Armed)
                {
                    string key = DeviceInventory.Key(name);
                    PowerDiff diff;
                    allowed.TryGetValue(key, out diff);
                    ChangeRecord interrupted;
                    pendingDevices.TryGetValue(key, out interrupted);
                    string label = Redactor.HardwareLabel(name);
                    if (label != name) { diff = null; interrupted = null; }
                    if (interrupted != null)
                    {
                        AddCells("Devices", true, new[] { 86, 0 }, Strings.Get("Wake.DevicePending"), label + "   ·   " + State(interrupted));
                        devices.Add(interrupted.Diff); disabled.Add(interrupted);
                    }
                    else
                    {
                        AddCells("Devices", false, new[] { 86, 0 }, Strings.Get(diff == null ? "Wake.DeviceViewOnly" : "Wake.DeviceArmed"), label);
                        devices.Add(diff); disabled.Add(null);
                    }
                }
                if (history != null)
                    foreach (ChangeRecord r in history.Where(h => h.Diff.Device && h.Restorable))
                    {
                        string name = DeviceName(r.Diff);
                        if (name == null || inspection.Devices.Armed.Contains(name) || Redactor.HardwareLabel(name) != name) continue;
                        AddCells("Devices", r.Interrupted, new[] { 86, 0 }, Strings.Get("Wake.DeviceDisabled"), name + "   ·   " + State(r));
                        devices.Add(r.Diff); disabled.Add(r);
                    }
            }
            if (devices.Count == 0) AddRow("Devices", Strings.Get(inspection == null || inspection.Devices.Armed == null ?
                "Wake.DevicesUnavailable" : "Wake.DevicesEmpty"));
            else Rows("Devices").SelectedIndex = preserveSelection && oldDevice >= 0 && oldDevice < devices.Count ? oldDevice : 0;

            Choices("Plans").Items.Clear();
            Choices("Presets").Items.Clear();
            if (inspection != null && inspection.Plans != null)
            {
                foreach (PowerPlan p in inspection.Plans)
                {
                    bool active = inspection.Active != null && inspection.Active.Id == p.Id;
                    Choices("Plans").Items.Add((active ? Strings.Get("Policy.ActivePrefix") : "") + Redactor.Label(p.Name) + "   ·   " + p.Id);
                    if (active && !preserveSelection) Choices("Plans").SelectedIndex = Choices("Plans").Items.Count - 1;
                }
                if (preserveSelection && oldPlan >= 0 && oldPlan < Choices("Plans").Items.Count) Choices("Plans").SelectedIndex = oldPlan;
                else if (Choices("Plans").SelectedIndex < 0 && inspection.Plans.Length > 0) Choices("Plans").SelectedIndex = 0;
            }
            options = inspection == null ? new PowerDiff[0] : inspection.Options(false).ToArray();
            foreach (PowerDiff diff in options) Choices("Presets").Items.Add(diff.Preset.Title);
            if (options.Length > 0)
                Choices("Presets").SelectedIndex = preserveSelection && oldPreset >= 0 && oldPreset < options.Length ? oldPreset : 0;
            if (history == null || history.Length == 0)
                AddRow("History", Strings.Get(history == null ? "Policy.HistoryUnavailable" : "Policy.HistoryEmpty"));
            else
            {
                foreach (ChangeRecord r in history)
                    AddCells("History", r.Interrupted, new[] { 82, 90, 0, 67 }, State(r), r.Created.ToLocalTime().ToString("MM-dd HH:mm"),
                        r.Diff.Describe(Redactor.HardwareLabel(DeviceName(r.Diff)), false), r.Id.ToString("N").Substring(0, 8));
                Rows("History").SelectedIndex = preserveSelection && oldHistory >= 0 && oldHistory < history.Length ?
                    oldHistory : Math.Max(0, Array.FindIndex(history, r => r.Interrupted));
            }
            Controls();
        }
    }
}
