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
            if (record.Diff.Plan != inspection.Active.Id) return "请先切换回快照所对应的电源计划，再刷新。";
            if (history.TakeWhile(r => r.Id != record.Id).Any(r => r.Restorable &&
                SnapshotManager.SameIndex(record.Diff, r.Diff))) return "同一项有较新的更改，请先恢复较新的快照。";
            PowerDiff diff = record.Diff;
            uint? current;
            if (diff.Device)
            {
                uint state;
                string name = inspection.Devices.Resolve(diff.DeviceKey, out state);
                if (name == null || Redactor.HardwareLabel(name) != name) return "设备无法唯一确认，请检查连接后刷新。";
                current = state;
            }
            else current = inspection.Indices(inspection.Active, diff.Preset.Setting)[diff.Preset.Ac ? 0 : 1];
            if (current == diff.After || (record.Interrupted && current == diff.Before)) return null;
            return current == diff.Before ? "当前已是原值，不能重复恢复。" : "当前值未知或已被其他操作更改，已停止。";
        }

        private void Controls()
        {
            bool ready = !inspecting && !authorizing && !exporting && review == null;
            bool supported = machine == null || machine.SupportsModernStandby != false;
            Set("RefreshLabel", inspecting ? "读取中" : "刷新");
            ButtonNamed("Approve").Content = authorizing ? "等待管理员复核…" : "锁定差异并授权 (UAC)";
            ButtonNamed("Study").Content = !supported ? "不支持现代待机" : authorizing && review == null ?
                "正在请求授权…" : "授权采集睡眠报告 (UAC)";
            ButtonNamed("RequestsButton").Content = authorizing && review == null ? "正在请求授权…" : "采集防睡请求 (UAC)";
            ButtonNamed("Study").ToolTip = supported ? "只读采集最近的 SleepStudy 会话" : "此设备仍可查看系统事件";
            ButtonNamed("Study").IsEnabled = ready && supported;
            ButtonNamed("RequestsButton").IsEnabled = ButtonNamed("Refresh").IsEnabled = ready;
            ButtonNamed("Export").IsEnabled = ready;
            ButtonNamed("Export").Content = exporting ? "正在导出…" : "导出脱敏诊断报告";
            ButtonNamed("Cancel").IsEnabled = review != null && !authorizing;
            if (review != null && !authorizing && !staleReview && (machine == null || machine.IsAdministrator != false ||
                machine.ActivePlan == null || machine.ActivePlan.Id != review.Diff.Plan))
            {
                staleReview = true;
                notice = "当前计划或权限已变化。请取消并刷新，重新预览。";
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
            ButtonNamed("EnableWake").ToolTip = deviceProblem ?? "从本机已确认的快照恢复设备唤醒";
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
            ButtonNamed("Rollback").ToolTip = problem ?? "预览所选快照的恢复范围";
            Set("Scope", history == null ? "快照清单不可用，已阻止写入" : problem != null ? problem :
                pending ? "存在未确认的操作。请先恢复标记为待恢复的快照。" :
                drifted ? "此项与上次写入的值或时间顺序不符，请先核对历史快照。" :
                machine != null && machine.IsAdministrator == true ? "请以普通权限打开主窗口，再按需授权。" :
                inspection != null && (!inspection.ListVerified || drift) ? "计划已变化或无法验证，请刷新后重试。" :
                !active && plan >= 0 ? "仅供查看。要修改预设，请选中标记为当前的电源计划。" :
                "上方为所选计划的 AC / DC 值。预设每次只改一项，写入前备份当前计划。");
        }

        private void Preview(PowerDiff diff, ChangeRecord restore)
        {
            if (inspecting || authorizing || exporting || review != null || machine.IsAdministrator != false) return;
            try
            {
                string name = DeviceName(diff);
                if (diff.Device && (name == null || Redactor.HardwareLabel(name) != name)) throw new InvalidOperationException();
                review = new ReviewTicket(diff, restore);
                Set("ReviewTitle", restore == null ? "Dry-Run · 确认差异" : "Dry-Run · 恢复快照");
                Set("Diff", diff.Describe(name, restore != null));
                string trustNote = ChangeStore.RunningFromProtectedLocation() ? "" :
                    "\n运行位置  便携/用户可写目录（如需管理员 ACL 目录保护，请使用安装版部署至 Program Files）";
                Set("ReviewDetail", "计划  " + diff.Plan + "\n" +
                    (diff.Device ? "影响此设备在所有电源计划下的唤醒权限。请保留其他唤醒方式。" :
                    "子组  " + diff.Preset.Setting.Group + "\n设置  " + diff.Preset.Setting.Setting) +
                    "\n" + (restore == null ? "仅在管理员复核通过后写入。写前保存 .pow 和原值。" :
                    "快照  " + restore.Id + (restore.Interrupted ? (diff.Device ? "\n已是原值时只验证恢复状态。" :
                    "\n若上次恢复中断，可能需要重新激活当前计划。") : "")) +
                    "\n差异指纹  " + review.Digest.Substring(0, 20) + trustNote);
                Find<Border>("Review").Visibility = Visibility.Visible;
                notice = "尚未写入 · 请核对变更对象、供电范围和原值";
                ShowPage();
                Controls();
            }
            catch (Exception) { CancelReview(); failed = true; notice = "无法验证设备或保存差异，请刷新后重试。"; ShowPage(); }
        }

        private void CancelReview()
        {
            if (review != null) review.Dispose();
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
            notice = "等待授权与核验…";
            Controls();
            ShowPage();
            string message;
            bool errorResult = false;
            try
            {
                string digest = write ? review.Lock() : null;
                var result = await Task.Run(() => ElevationBroker.Exchange(action, digest));
                if (!result.Success) { message = result.Message; errorResult = true; }
                else if (action == ElevationAction.SleepStudy)
                {
                    sessions = result.Value.Sessions; studyAt = DateTime.Now; message = null;
                }
                else if (action == ElevationAction.Requests)
                {
                    requests = result.Value.Requests; requestsAt = DateTime.Now; message = null;
                }
                else message = "已回读核实 · " + (review != null && review.Restore != null ? "已恢复修改前的值" : "已应用，可在策略页回滚");
            }
            catch (Exception) { message = "操作未确认，请刷新并核对快照。"; errorResult = true; }
            authorizing = false;
            if (closed) { TryShutdown(); return; }
            CancelReview();
            failed = errorResult;
            notice = message;
            UpdateLists();
            Refresh();
            if (write) InspectAsync();
        }

        private async void ExportReport()
        {
            if (closed || inspecting || authorizing || exporting || review != null) return;
            Microsoft.Win32.SaveFileDialog dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "导出脱敏诊断报告", Filter = "Markdown (*.md)|*.md|JSON (*.json)|*.json",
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
                failed = true; notice = "无法选择导出位置，请重试。";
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
            notice = "正在生成脱敏报告…";
            Controls();
            ShowPage();
            try
            {
                await Task.Yield();
                await Task.Run(() => data.Export(path, string.Equals(System.IO.Path.GetExtension(path),
                    ".json", StringComparison.OrdinalIgnoreCase)));
                failed = false;
                notice = "已导出脱敏报告 · 未采集的项目会单独标明";
            }
            catch (Exception) { failed = true; notice = "导出未完成。请检查格式、权限和脱敏结果。"; }
            finally
            {
                exporting = false;
                if (!closed) { Controls(); ShowPage(); }
                TryShutdown();
            }
        }

        private static string Count(Array data) { return data == null ? "未知" : data.Length.ToString(); }
        private static string Percent(double? value) { return value.HasValue ? value.Value.ToString("0.#") + "%" : "未知"; }
        private static string Duration(TimeSpan? time)
        {
            return !time.HasValue ? "未知" : string.Format("{0}:{1:00}:{2:00}", (int)time.Value.TotalHours, time.Value.Minutes, time.Value.Seconds);
        }
        private static string Time(DateTimeOffset? stamp)
        {
            return stamp.HasValue ? stamp.Value.ToLocalTime().ToString("MM-dd HH:mm") : "未知";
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
            string state = exporting ? "导出中" : authorizing ? "等待授权" : staleReview ? "预览过期" : review != null ? "待确认" :
                pending && page > 1 ? "待恢复" : issue ? "需核对" : loading ? "读取中" : unsupported ? "不支持" :
                unknown ? "未知" : needsAccess ? "需管理员授权" : page == 0 ? "实时监测" :
                page == 3 ? "只读预览" : "已采集";
            bool warn = issue || needsAccess || review != null || authorizing;
            bool quiet = loading || unknown || unsupported;
            Find<Border>("StateBadge").Background = (Brush)Window.FindResource(quiet ? "Subtle" : warn ? "WarningFill" : "SuccessFill");
            Find<TextBlock>("PageState").Foreground = (Brush)Window.FindResource(quiet ? "Muted" : warn ? "Warning" : "Success");
            Set("PageState", state);
            Set("Workflow", pending ? "待恢复 · 请核对快照" : authorizing ? "等待授权结果" : review != null ?
                "Dry-Run · 尚未写入" : page == 0 ? "每 5 秒刷新" : "按需刷新");
            Find<TextBlock>("Workflow").Foreground = (Brush)Window.FindResource(pending ? "Warning" : "Success");
        }

        private void ShowMetrics(int page)
        {
            Badge(page);
            if (page == 0)
            {
                string[] labels = { "电池电量", "电池健康度", "循环次数", "电源计划" };
                for (int i = 0; i < 4; i++)
                {
                    Set("Label" + i, labels[i]);
                    Find<TextBlock>("Label" + i).ToolTip = null;
                }
                foreach (string key in new[] { "Highlight", "Description", "Health", "Voltage", "Standby", "Battery" })
                    Find<TextBlock>(key).ToolTip = Find<TextBlock>(key).Text;
                return;
            }
            Choices("Packs").Visibility = Visibility.Collapsed;
            string status = "只读探测 · 未知";
            if (page == 1)
            {
                bool s3 = machine.SupportsModernStandby == false;
                status = s3 ? "不支持现代待机，可查看系统睡眠与唤醒事件" :
                    studyAt.HasValue ? "采集于 " + studyAt.Value.ToString("HH:mm:ss") + " · 橙色标记异常会话" : "可先查看系统事件，授权后分析待机掉电";
                Metric(0, "睡眠会话", s3 ? "不支持" : sessions == null ? "待采集" : Count(sessions), s3 ? "仅查看事件" : "按开始时间倒序");
                Metric(1, "异常掉电", sessions == null ? "未知" : sessions.Count(s => s.HighDrain).ToString(), "≥10 分钟 · ≥1%/时");
                Metric(2, "深度省电不足", sessions == null ? "未知" : sessions.Count(s => s.LowDrips).ToString(), "DRIPS < 80%");
                Metric(3, "系统事件", inspection == null ? "未知" : Count(inspection.Events), "最近 256 条内");
            }
            else if (page == 2)
            {
                WakeHistory wake = inspection == null ? null : inspection.Wake;
                status = "上次唤醒 · " + (wake == null ? "未知" : wake.Count == 0 ? "系统未记录唤醒历史" :
                    wake.Sources.Length == 0 ? "来源未知" : string.Join("  ·  ", wake.Sources.Select(Redactor.Label)));
                Metric(0, "防睡请求", requests == null ? "待采集" : Count(requests),
                    requestsAt.HasValue ? requestsAt.Value.ToString("HH:mm:ss") + " 采集" : "需要授权");
                Metric(1, "阻止睡眠", requests == null ? "未知" : requests.Count(p => p.Kind == RequestKind.System).ToString(), "SYSTEM");
                Metric(2, "阻止熄屏", requests == null ? "未知" : requests.Count(p => p.Kind == RequestKind.Display).ToString(), "DISPLAY");
                Metric(3, "唤醒设备", inspection == null ? "未知" : Count(inspection.Devices.Armed), "已启用唤醒");
            }
            else
            {
                int selected = Choices("Plans").SelectedIndex;
                PowerPlan plan = inspection == null || inspection.Plans == null || selected < 0 || selected >= inspection.Plans.Length ?
                    null : inspection.Plans[selected];
                status = "当前激活 · " + (machine.ActivePlan == null ? "未知" : Redactor.Label(machine.ActivePlan.Name));
                for (int i = 0; i < PolicySetting.All.Length; i++)
                {
                    PolicySetting key = PolicySetting.All[i];
                    uint?[] values = inspection == null ? new uint?[2] : inspection.Indices(plan, key);
                    bool unavailable = key == PolicySetting.Network && machine.SupportsModernStandby == false;
                    Metric(i, key.Name, unavailable ? "不支持" : key.Format(values[0]), unavailable ? "不支持" : "DC   " + key.Format(values[1]));
                    string shortName = key == PolicySetting.Cpu ? "CPU 上限" : key == PolicySetting.Usb ? "USB 暂停" : key.Name;
                    Set("Label" + i, shortName + " · AC");
                    Find<TextBlock>("Label" + i).ToolTip = key.Name + " · 接通电源";
                }
            }
            string line = notice ?? (inspecting ? "正在读取系统记录…" : status);
            Set("Battery", line);
            Find<TextBlock>("Battery").ToolTip = line;
            Set("Updated", inspected.HasValue ? inspected.Value.ToString("HH:mm:ss") + " 读取" : "尚未刷新");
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

        private void SleepDetails()
        {
            int i = Rows("Timeline").SelectedIndex;
            SleepSession item = sessions != null && i >= 0 && i < sessions.Length ? sessions[i] : null;
            Rows("Offenders").Items.Clear();
            Rows("Events").Items.Clear();
            if (item == null || item.Offenders.Count == 0) AddRow("Offenders", item == null ? "请选择睡眠会话" : "报告未提供活跃来源");
            else
                foreach (Offender o in item.Offenders.OrderByDescending(o => o.ActivePercent))
                    AddCells("Offenders", false, new[] { 47, 60, 0 }, Percent(o.ActivePercent), Duration(o.ActiveTime),
                        Redactor.OwnerLabel(o.Name) + "  ·  " + Redactor.Label(o.Type));
            PowerEvent[] log = inspection == null ? null : inspection.Events;
            bool match = item != null && item.Start.HasValue && item.End.HasValue;
            Set("EventTitle", match ? "关联事件 · 前后 2 分钟" : "睡眠与唤醒事件");
            if (log != null)
                foreach (PowerEvent e in log)
                    if (!match || (e.Time - item.Start.Value).TotalMinutes >= -2 && (e.Time - item.End.Value).TotalMinutes <= 2)
                        AddCells("Events", false, new[] { 85, 0, 27 }, Time(e.Time), e.Summary, e.Id.ToString());
            if (Rows("Events").Items.Count == 0) AddRow("Events", log == null ? "事件日志不可用" : "暂无匹配事件");
        }

        private string DeviceName(PowerDiff diff)
        {
            uint value;
            return !diff.Device || inspection == null ? null : inspection.Devices.Resolve(diff.DeviceKey, out value);
        }

        private static string State(ChangeRecord r)
        {
            if (r.Interrupted) return "待恢复";
            if (r.State == SnapshotState.Applied) return "已应用";
            return r.State == SnapshotState.RolledBack ? "已回滚" : "未执行";
        }

        private void UpdateLists()
        {
            foreach (string list in new[] { "Timeline", "Devices", "Requests", "History" }) Rows(list).Items.Clear();
            if (sessions == null || sessions.Length == 0)
                AddRow("Timeline", machine != null && machine.SupportsModernStandby == false ? "传统睡眠模式 · 请查看下方系统事件" :
                    sessions == null ? "点击上方授权采集，查看各次待机的电量变化和深度省电比例。" : "报告里暂无睡眠会话。下次唤醒后可重新采集。");
            else
            {
                foreach (SleepSession s in sessions)
                {
                    string end = s.Start.HasValue && s.End.HasValue && s.Start.Value.LocalDateTime.Date == s.End.Value.LocalDateTime.Date ?
                        s.End.Value.ToLocalTime().ToString("HH:mm") : Time(s.End);
                    AddCells("Timeline", s.LowDrips || s.HighDrain, new[] { 168, 57, 124, 88, 0 },
                        Time(s.Start) + " → " + end, Duration(s.Duration),
                        (s.EnergyChangeMWh.HasValue ? s.EnergyChangeMWh + " mWh" : "未知") + "  " +
                        Percent(s.EnergyChangePercent), "DRIPS " + Percent(s.DripsPercent),
                        s.Type == "Modern Standby" ? "现代待机" : s.Type == "Sleep" ? "睡眠" : Redactor.Label(s.Type));
                }
                Rows("Timeline").SelectedIndex = 0;
            }
            SleepDetails();
            if (requests == null || requests.Length == 0)
                AddRow("Requests", requests == null ? "尚未采集。授权后可查看正在阻止睡眠或熄屏的来源。" : "采集时没有活动请求");
            else
                foreach (PowerRequest p in requests)
                    AddCells("Requests", false, new[] { 164, 82, 0 },
                        p.Kind == RequestKind.PerformanceBoost ? "PERFBOOST" : p.Kind.ToString().ToUpperInvariant(),
                        p.OwnerKind == RequestOwner.Process ? "进程" : p.OwnerKind == RequestOwner.Service ? "服务" :
                        p.OwnerKind == RequestOwner.Driver ? "驱动" : "未知", Redactor.OwnerLabel(p.Owner));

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
                        AddCells("Devices", true, new[] { 76, 0 }, "待恢复", label + "   ·   " + State(interrupted));
                        devices.Add(interrupted.Diff); disabled.Add(interrupted);
                    }
                    else
                    {
                        AddCells("Devices", false, new[] { 76, 0 }, diff == null ? "仅查看" : "已启用", label);
                        devices.Add(diff); disabled.Add(null);
                    }
                }
                if (history != null)
                    foreach (ChangeRecord r in history.Where(h => h.Diff.Device && h.Restorable))
                    {
                        string name = DeviceName(r.Diff);
                        if (name == null || inspection.Devices.Armed.Contains(name) || Redactor.HardwareLabel(name) != name) continue;
                        AddCells("Devices", r.Interrupted, new[] { 76, 0 }, "已禁用", name + "   ·   " + State(r));
                        devices.Add(r.Diff); disabled.Add(r);
                    }
            }
            if (devices.Count == 0) AddRow("Devices", inspection == null || inspection.Devices.Armed == null ? "设备查询不可用" : "没有可唤醒设备");
            else Rows("Devices").SelectedIndex = 0;

            Choices("Plans").Items.Clear();
            Choices("Presets").Items.Clear();
            if (inspection != null && inspection.Plans != null)
            {
                foreach (PowerPlan p in inspection.Plans)
                {
                    bool active = inspection.Active != null && inspection.Active.Id == p.Id;
                    Choices("Plans").Items.Add((active ? "当前   " : "") + Redactor.Label(p.Name) + "   ·   " + p.Id);
                    if (active) Choices("Plans").SelectedIndex = Choices("Plans").Items.Count - 1;
                }
                if (Choices("Plans").SelectedIndex < 0 && inspection.Plans.Length > 0) Choices("Plans").SelectedIndex = 0;
            }
            options = inspection == null ? new PowerDiff[0] : inspection.Options(false).ToArray();
            foreach (PowerDiff diff in options) Choices("Presets").Items.Add(diff.Preset.Title);
            if (options.Length > 0) Choices("Presets").SelectedIndex = 0;
            if (history == null || history.Length == 0)
                AddRow("History", history == null ? "快照清单不可用" : "暂无快照。授权写入前将自动备份。");
            else
            {
                foreach (ChangeRecord r in history)
                    AddCells("History", r.Interrupted, new[] { 63, 90, 0, 67 }, State(r), r.Created.ToLocalTime().ToString("MM-dd HH:mm"),
                        r.Diff.Describe(Redactor.HardwareLabel(DeviceName(r.Diff)), false), r.Id.ToString("N").Substring(0, 8));
                Rows("History").SelectedIndex = Math.Max(0, Array.FindIndex(history, r => r.Interrupted));
            }
            Controls();
        }
    }
}
