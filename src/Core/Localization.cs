using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace PowerDesk.Core
{
    public enum AppLanguage { ZhCn, EnUs }

    internal static class Strings
    {
        private const int MaxConfigBytes = 128;
        private static int current = (int)AppLanguage.ZhCn;

        private static readonly Dictionary<string, string> Zh = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "App.Title", "PowerDesk · 电源管家" },
            { "App.BrandSubtitle", "电源管家" },
            { "App.FooterVersion", "按需授权  ·  v{0}" },
            { "App.LangToggle", "中文 / EN" },
            { "App.LangToggleTooltip", "切换界面语言（中文 / English）" },

            { "Common.Unknown", "未知" },
            { "Common.Unsupported", "不支持" },
            { "Common.None", "无记录" },
            { "Common.NotCollected", "未采集或不可用" },
            { "Common.Loading", "读取中" },
            { "Common.Reading", "正在读取" },
            { "Common.Refresh", "刷新" },
            { "Common.RefreshTooltip", "重新读取系统状态（F5）" },
            { "Common.UpdatedAt", "{0} 更新" },
            { "Common.ReadAt", "{0} 读取" },
            { "Common.NotRefreshed", "尚未刷新" },

            { "Nav.Overview", "总览与电池" },
            { "Nav.Sleep", "睡眠审计" },
            { "Nav.Wake", "防睡与唤醒" },
            { "Nav.Policy", "策略与快照" },
            { "Nav.OverviewTooltip", "总览与电池（Ctrl+1）" },
            { "Nav.SleepTooltip", "睡眠审计（Ctrl+2）" },
            { "Nav.WakeTooltip", "防睡与唤醒（Ctrl+3）" },
            { "Nav.PolicyTooltip", "策略与快照（Ctrl+4）" },

            { "Status.PrivilegeLabel", "权限  " },
            { "Status.DeviceLabel", "设备  " },
            { "Status.DeviceTooltip", "根据系统电池的检测结果推断" },
            { "Status.PlanLabel", "电源计划  " },
            { "Privilege.Unknown", "未知" },
            { "Privilege.Admin", "管理员" },
            { "Privilege.Standard", "标准用户" },
            { "Device.Unknown", "未知" },
            { "Device.Laptop", "笔记本" },
            { "Device.Desktop", "台式机" },

            { "Source.Unknown", "供电未知" },
            { "Source.Ac", "交流电源" },
            { "Source.Battery", "电池供电" },
            { "Source.NoAc", "未接入交流电源" },

            { "Overview.StandbyPrefix", "现代待机 · {0}" },
            { "Overview.StandbyYes", "支持" },
            { "Overview.StandbyNo", "不支持" },
            { "Overview.PackSelector", "切换电池" },
            { "Overview.PackItem", "电池 {0}" },
            { "Overview.LabelCharge", "电池电量" },
            { "Overview.LabelHealth", "电池健康度" },
            { "Overview.LabelCycles", "循环次数" },
            { "Overview.LabelPlan", "电源计划" },
            { "Overview.BatteryAbsent", "未检测到系统电池" },
            { "Overview.BatteryNameUnknown", "电池名称未知" },
            { "Overview.VendorUnknown", "厂商未知" },
            { "Overview.NoBattery", "无电池" },
            { "Overview.PowerCharging", "充电 {0} mW" },
            { "Overview.PowerDischarging", "放电 {0} mW" },
            { "Overview.PowerLive", "实时功率 {0} mW" },
            { "Overview.PowerFallback", "功率{0}" },
            { "Overview.CapacityPair", "{0} / {1} mWh" },
            { "Overview.CapacityFallback", "满充 / 设计容量{0}" },
            { "Overview.CapacityTooltip", "满充容量 / 设计容量" },
            { "Overview.CyclesTooltip", "未提供有效计数或驱动返回 0 时显示未知" },
            { "Overview.VoltageValue", "电压 {0} mV" },
            { "Overview.VoltageUnsupported", "电压不支持" },
            { "Overview.VoltageUnknown", "电压未知" },
            { "Overview.TrendTitle", "满充容量趋势" },
            { "Overview.TrendSummary", "{0}近 30 天  ·  按区间起始日  ·  {1} 个采样点" },
            { "Overview.TrendWholeSystem", "整机 · " },
            { "Overview.ChartEmpty", "暂无满充容量记录" },
            { "Overview.ChartEmptyDefault", "暂无容量历史" },
            { "Overview.ChartAbsent", "未检测到电池" },
            { "Overview.ChartLoading", "正在采集容量历史…" },
            { "Chart.To", " 至 " },
            { "Overview.UsageTitle", "近期使用" },
            { "Overview.UsageSubtitle", "电池供电时的活跃时长与总耗电" },
            { "Overview.Collect", "重新采集电池报告" },
            { "Overview.Collecting", "采集中…" },
            { "Overview.NoUsageAbsent", "此设备无电池使用记录" },
            { "Overview.NoUsageEmpty", "暂无每日使用记录" },
            { "Overview.DayFormat", "MM月dd日" },
            { "Overview.DurationUnknown", "时长未知" },
            { "Overview.DurationFormat", "{0} 小时 {1} 分钟" },
            { "Overview.EnergyUnknown", "耗电未知" },
            { "Overview.CollectedAt", "采集于 {0}" },
            { "Overview.NotCollected", "尚未采集" },
            { "Overview.ReportAbsent", "未检测到系统电池，无需采集报告" },
            { "Overview.ReportCollecting", "正在采集电池报告…" },
            { "Overview.ReportLast", "{0} · 上次{1}" },
            { "Overview.ReportFailed", "电池报告采集失败，请重试" },

            { "Badge.Exporting", "导出中" },
            { "Badge.Authorizing", "等待授权" },
            { "Badge.StaleReview", "预览过期" },
            { "Badge.PendingConfirm", "待确认" },
            { "Badge.PendingRecovery", "待恢复" },
            { "Badge.Check", "需核对" },
            { "Badge.Loading", "读取中" },
            { "Badge.Unsupported", "不支持" },
            { "Badge.Unknown", "未知" },
            { "Badge.NeedsAdmin", "需管理员授权" },
            { "Badge.Live", "实时监测" },
            { "Badge.ReadOnlyPreview", "只读预览" },
            { "Badge.Collected", "已采集" },

            { "Workflow.PendingRecovery", "待恢复 · 请核对快照" },
            { "Workflow.Authorizing", "等待授权结果" },
            { "Workflow.DryRun", "Dry-Run · 尚未写入" },
            { "Workflow.Every5s", "每 5 秒刷新" },
            { "Workflow.OnDemand", "按需刷新" },

            { "Sleep.TimelineTitle", "睡眠时间轴" },
            { "Sleep.TimelineName", "睡眠会话" },
            { "Sleep.TopTitle", "主要活跃来源" },
            { "Sleep.TopTooltip", "Top Offenders · 按活跃占比排序" },
            { "Sleep.OffendersName", "会话活跃来源" },
            { "Sleep.EventTitle", "睡眠与唤醒事件" },
            { "Sleep.EventTitleMatched", "关联事件 · 前后 2 分钟" },
            { "Sleep.EventsName", "睡眠关联事件" },
            { "Sleep.StudyButton", "授权采集睡眠报告 (UAC)" },
            { "Sleep.StudyUnsupported", "不支持现代待机" },
            { "Sleep.StudyRequesting", "正在请求授权…" },
            { "Sleep.StudyTooltip", "只读采集最近的 SleepStudy 会话" },
            { "Sleep.StudyUnsupportedTooltip", "此设备仍可查看系统事件" },
            { "Sleep.ExportButton", "导出脱敏报告" },
            { "Sleep.Exporting", "正在导出…" },
            { "Sleep.ExportDialogTitle", "导出脱敏诊断报告" },
            { "Sleep.CopyButton", "复制脱敏摘要" },
            { "Sleep.CopyTooltip", "复制脱敏 Markdown 摘要到剪贴板" },
            { "Advice.Networking", "排查提示：主要活跃来源属网络类别。可对照附近系统事件，并查看策略页的现代待机联网状态。" },
            { "Advice.DeviceDriver", "排查提示：主要活跃来源属设备/驱动类别。可到“防睡与唤醒”核对唤醒设备与防睡请求，必要时核查驱动版本。" },
            { "Advice.ProcessService", "排查提示：主要活跃来源属进程/服务/激活器类别。可采集防睡请求核对是否存在对应后台活动。" },
            { "Advice.Processor", "排查提示：主要活跃来源属处理器类别。可结合系统事件与后台任务排查持续唤醒原因。" },
            { "Advice.GenericBoth", "排查提示：同时出现高掉电与低 DRIPS。建议对照附近系统事件与“防睡与唤醒”请求记录。" },
            { "Advice.GenericLowDrips", "排查提示：DRIPS 低于 80%。建议结合上方活跃来源与系统事件确认是否频繁退出深度待机。" },
            { "Advice.GenericHighDrain", "排查提示：待机掉电率偏高（≥1%/时）。建议对照电池健康、活跃来源与唤醒事件继续排查。" },
            { "Sleep.MetricSessions", "睡眠会话" },
            { "Sleep.MetricSessionsPending", "待采集" },
            { "Sleep.MetricSessionsS3", "仅查看事件" },
            { "Sleep.MetricSessionsDesc", "按开始时间倒序" },
            { "Sleep.MetricHighDrain", "异常掉电" },
            { "Sleep.MetricHighDrainDesc", "≥10 分钟 · ≥1%/时" },
            { "Sleep.MetricLowDrips", "深度省电不足" },
            { "Sleep.MetricLowDripsDesc", "DRIPS < 80%" },
            { "Sleep.MetricEvents", "系统事件" },
            { "Sleep.MetricEventsDesc", "最近 256 条内" },
            { "Sleep.StatusS3", "不支持现代待机，可查看系统睡眠与唤醒事件" },
            { "Sleep.StatusCollected", "采集于 {0} · 橙色标记异常会话" },
            { "Sleep.StatusInitial", "可先查看系统事件，授权后分析待机掉电" },
            { "Sleep.EmptyS3", "传统睡眠模式 · 请查看下方系统事件" },
            { "Sleep.EmptyNeedStudy", "点击上方授权采集，查看各次待机的电量变化和深度省电比例。" },
            { "Sleep.EmptyNone", "报告里暂无睡眠会话。下次唤醒后可重新采集。" },
            { "Sleep.OffendersSelect", "请选择睡眠会话" },
            { "Sleep.OffendersNone", "报告未提供活跃来源" },
            { "Sleep.EventsUnavailable", "事件日志不可用" },
            { "Sleep.EventsNone", "暂无匹配事件" },
            { "Sleep.TypeModernStandby", "现代待机" },
            { "Sleep.TypeSleep", "睡眠" },
            { "Sleep.TypeConnectedStandby", "连接待机" },
            { "Sleep.TypeScreenOff", "息屏" },
            { "Sleep.TypeHibernate", "休眠" },
            { "Sleep.OffenderDevice", "设备" },
            { "Sleep.OffenderDriver", "驱动程序" },
            { "Sleep.OffenderProcess", "进程" },
            { "Sleep.OffenderService", "服务" },
            { "Sleep.OffenderProcessor", "处理器" },
            { "Sleep.OffenderNetworking", "网络" },
            { "Sleep.OffenderActivator", "激活器" },

            { "Wake.RequestsTitle", "防睡进程与驱动" },
            { "Wake.RequestsName", "防睡请求" },
            { "Wake.RequestsButton", "采集防睡请求 (UAC)" },
            { "Wake.DevicesTitle", "设备唤醒权限" },
            { "Wake.DevicesName", "设备唤醒列表" },
            { "Wake.DisableButton", "禁用唤醒" },
            { "Wake.EnableButton", "恢复唤醒" },
            { "Wake.EnableTooltip", "从本机已确认的快照恢复设备唤醒" },
            { "Wake.MetricRequests", "防睡请求" },
            { "Wake.MetricRequestsPending", "待采集" },
            { "Wake.MetricRequestsCollected", "{0} 采集" },
            { "Wake.MetricRequestsDesc", "需要授权" },
            { "Wake.MetricSystem", "阻止睡眠" },
            { "Wake.MetricDisplay", "阻止熄屏" },
            { "Wake.MetricDevices", "唤醒设备" },
            { "Wake.MetricDevicesDesc", "已启用唤醒" },
            { "Wake.StatusPrefix", "上次唤醒 · {0}" },
            { "Wake.StatusEmpty", "系统未记录唤醒历史" },
            { "Wake.StatusSourceUnknown", "来源未知" },
            { "Wake.RequestsEmptyNeed", "尚未采集。授权后可查看正在阻止睡眠或熄屏的来源。" },
            { "Wake.RequestsEmptyNone", "采集时没有活动请求" },
            { "Wake.OwnerProcess", "进程" },
            { "Wake.OwnerService", "服务" },
            { "Wake.OwnerDriver", "驱动" },
            { "Wake.DevicePending", "待恢复" },
            { "Wake.DeviceViewOnly", "仅查看" },
            { "Wake.DeviceArmed", "已启用" },
            { "Wake.DeviceDisabled", "已禁用" },
            { "Wake.DevicesUnavailable", "设备查询不可用" },
            { "Wake.DevicesEmpty", "没有可唤醒设备" },

            { "Policy.PlanTitle", "系统计划" },
            { "Policy.PlansName", "查看电源计划" },
            { "Policy.PresetTitle", "当前计划预设" },
            { "Policy.PresetsName", "选择单项预设" },
            { "Policy.PreviewButton", "预览差异" },
            { "Policy.HistoryTitle", "历史快照" },
            { "Policy.HistoryName", "历史快照列表" },
            { "Policy.RollbackButton", "回滚到修改前快照" },
            { "Policy.RollbackTooltip", "预览所选快照的恢复范围" },
            { "Policy.ActivePrefix", "当前   " },
            { "Policy.StatusActive", "当前激活 · {0}" },
            { "Policy.LabelCpuShort", "CPU 上限" },
            { "Policy.LabelUsbShort", "USB 暂停" },
            { "Policy.LabelNetworkShort", "现代待机联网" },
            { "Policy.LabelAcSuffix", "{0} · AC" },
            { "Policy.LabelAcTooltip", "{0} · 接通电源" },
            { "Policy.DcPrefix", "DC   {0}" },
            { "Policy.HistoryUnavailable", "快照清单不可用" },
            { "Policy.HistoryEmpty", "暂无快照。授权写入前将自动备份。" },
            { "Policy.ScopeHistoryMissing", "快照清单不可用，已阻止写入" },
            { "Policy.ScopePending", "存在未确认的操作。请先恢复标记为待恢复的快照。" },
            { "Policy.ScopeDrifted", "此项与上次写入的值或时间顺序不符，请先核对历史快照。" },
            { "Policy.ScopeAdminWindow", "请以普通权限打开主窗口，再按需授权。" },
            { "Policy.ScopePlanUnverified", "计划已变化或无法验证，请刷新后重试。" },
            { "Policy.ScopeReadOnlyPlan", "仅供查看。要修改预设，请选中标记为当前的电源计划。" },
            { "Policy.ScopeDefault", "上方为所选计划的 AC / DC 值。预设每次只改一项，写入前备份当前计划。" },
            { "Policy.RecoveryWrongPlan", "请先切换回快照所对应的电源计划，再刷新。" },
            { "Policy.RecoveryNewerExists", "同一项有较新的更改，请先恢复较新的快照。" },
            { "Policy.RecoveryDeviceMissing", "设备无法唯一确认，请检查连接后刷新。" },
            { "Policy.RecoveryAlreadyOriginal", "当前已是原值，不能重复恢复。" },
            { "Policy.RecoveryExternalChange", "当前值未知或已被其他操作更改，已停止。" },

            { "Setting.Lid", "合盖动作" },
            { "Setting.Lid.0", "无操作" },
            { "Setting.Lid.1", "睡眠" },
            { "Setting.Lid.2", "休眠" },
            { "Setting.Lid.3", "关机" },
            { "Setting.Cpu", "最大处理器状态" },
            { "Setting.Usb", "USB 选择性暂停" },
            { "Setting.Usb.0", "禁用" },
            { "Setting.Usb.1", "启用" },
            { "Setting.Network", "现代待机联网" },
            { "Setting.Network.0", "断开" },
            { "Setting.Network.1", "保持连接" },
            { "Setting.Network.2", "系统管理" },
            { "Preset.ScopeAc", "接通电源 AC" },
            { "Preset.ScopeDc", "使用电池 DC" },
            { "Diff.Allow", "允许" },
            { "Diff.Block", "禁止" },
            { "Diff.DeviceTitle", "设备唤醒 · {0}（整机）" },

            { "Snapshot.Pending", "待恢复" },
            { "Snapshot.Applied", "已应用" },
            { "Snapshot.RolledBack", "已回滚" },
            { "Snapshot.NotExecuted", "未执行" },

            { "Review.TitleApply", "Dry-Run · 确认差异" },
            { "Review.TitleRestore", "Dry-Run · 恢复快照" },
            { "Review.Approve", "锁定差异并授权 (UAC)" },
            { "Review.Approving", "等待管理员复核…" },
            { "Review.Cancel", "取消" },
            { "Review.Hint", "授权后请再次核对原值" },
            { "Review.LinePlan", "计划  {0}" },
            { "Review.LineDeviceScope", "影响此设备在所有电源计划下的唤醒权限。请保留其他唤醒方式。" },
            { "Review.LineSettingScope", "子组  {0}\n设置  {1}" },
            { "Review.LineApplyNote", "仅在管理员复核通过后写入。写前保存 .pow 和原值。" },
            { "Review.LineSnapshot", "快照  {0}" },
            { "Review.LineInterruptedDevice", "\n已是原值时只验证恢复状态。" },
            { "Review.LineInterruptedSetting", "\n若上次恢复中断，可能需要重新激活当前计划。" },
            { "Review.LineFingerprint", "\n差异指纹  {0}" },
            { "Review.PortableNote", "\n运行位置  便携/用户可写目录（如需管理员 ACL 目录保护，请使用安装版部署至 Program Files）" },
            { "Review.NoticeNotWritten", "尚未写入 · 请核对变更对象、供电范围和原值" },
            { "Review.NoticeStale", "当前计划或权限已变化。请取消并刷新，重新预览。" },
            { "Review.NoticeVerifyFailed", "无法验证设备或保存差异，请刷新后重试。" },
            { "Review.ClosingWhileAuthorizing", "请先完成或取消授权。" },

            { "Notice.Inspecting", "正在读取系统记录…" },
            { "Notice.Authorizing", "等待授权与核验…" },
            { "Notice.VerifiedRestore", "已回读核实 · 已恢复修改前的值" },
            { "Notice.VerifiedApply", "已回读核实 · 已应用，可在策略页回滚" },
            { "Notice.Unconfirmed", "操作未确认，请刷新并核对快照。" },
            { "Notice.ExportDialogError", "无法选择导出位置，请重试。" },
            { "Notice.Exporting", "正在生成脱敏报告…" },
            { "Notice.Exported", "已导出脱敏报告 · 未采集的项目会单独标明" },
            { "Notice.ExportFailed", "导出未完成。请检查格式、权限和脱敏结果。" },
            { "Notice.CopiedSummary", "已复制脱敏摘要到剪贴板" },
            { "Notice.CopyFailed", "复制未完成，请检查剪贴板权限和脱敏结果。" },

            { "Confirm.Title", "PowerDesk · 管理员复核" },
            { "Confirm.RestoreHeading", "确认恢复此快照？" },
            { "Confirm.ApplyHeading", "确认执行以下更改？" },
            { "Confirm.Plan", "\n计划  {0}" },
            { "Confirm.Fingerprint", "\n差异指纹  {0}" },
            { "Confirm.Snapshot", "\n快照  {0}" },
            { "Confirm.BackupHash", "\n备份 SHA-256  {0}" },
            { "Confirm.PortableNote", "\n注意：当前正从便携或用户可写目录运行。如需管理员目录保护，请使用安装版部署至 Program Files。" },
            { "Confirm.InterruptedDevice", "若已恢复原值，仅核对并完成恢复记录。" },
            { "Confirm.InterruptedSetting", "已是原值时不会重写设置。若上次恢复中断，将重新激活当前计划。" },
            { "Confirm.Normal", "请与普通窗口的差异逐项核对。任何不一致都应取消。" },

            { "Event.1", "唤醒记录" },
            { "Event.42", "进入睡眠" },
            { "Event.107", "从睡眠恢复" },
            { "Event.506", "进入现代待机" },
            { "Event.507", "退出现代待机" },

            { "Diag.Title", "# PowerDesk 脱敏诊断" },
            { "Diag.Intro", "来源编号仅在本报告内有效。时间含时区，时长以秒计。" },
            { "Diag.Batteries", "电池健康" },
            { "Diag.Sessions", "睡眠会话（负值为掉电）" },
            { "Diag.Offenders", "活跃来源" },
            { "Diag.Requests", "防睡请求" },
            { "Diag.LastWake", "唤醒历史" },
            { "Diag.Armed", "已启用唤醒的设备" },
            { "Diag.Events", "系统电源事件" },

            { "Error.ProbeUnavailable", "探测不可用" },
            { "Error.UnauthorizedAction", "未授权的提权动作" },
            { "Error.ElevationDenied", "提权已取消或无法验证结果" },
            { "Error.Conflict", "原值或设备已变化，停止操作。请刷新核对。" },
            { "Error.RecoveryRequired", "写入结果待核实，请到策略页恢复快照。" },
            { "Error.Integrity", "备份或校验未通过。请检查快照状态。" },
            { "Error.MirrorLag", "更改已提交，但公开快照镜像暂被其他程序占用，请稍后刷新核对。" },
            { "Error.ProcessFailed", "采集失败或报告格式不支持。" },
            { "Error.Denied", "授权取消或结果未确认，请刷新核对。" },
            { "Error.UseReportApi", "请使用报告采集接口" },
            { "Error.SleepReportTooLarge", "睡眠报告过大" },
            { "Error.InvalidReportFile", "报告文件无效" },
            { "Error.ReportTooLarge", "报告过大" },
            { "Error.BatteryTimeout", "采集超时，请重试" },
            { "Error.BatteryInvalid", "电池报告不完整或格式不受支持" },
            { "Error.BatteryTooLarge", "电池报告超出大小限制" },
            { "Error.Cancelled", "采集已取消" },
            { "Error.InvalidCommand", "无效的命令或超时" },
            { "Error.RunnerFailed", "进程执行、解码或临时文件清理失败" },
            { "Error.ProcessTimeout", "子进程或管道超时" },
            { "Error.ProcessExitCode", "子进程退出码 {0}" },
            { "Error.ProcessOutputLimit", "子进程输出过大" },
            { "Error.ReadBatteryStatus", "无法读取供电状态" },
            { "Error.StandbyUnknown", "待机能力未知" },
            { "Error.ReadActivePlan", "无法读取当前计划" },
            { "Error.WmiUnavailable", "未能获取实时电池数据" },
            { "Error.TxRecovery", "存在未确认的写入，只能核对后恢复" },
            { "Error.TxConflict", "计划、设备或原值已变化，已停止" },
            { "Error.TxDenied", "未确认操作" },
            { "Error.TxIntegrity", "快照、备份或授权校验失败，已停止" },
            { "Error.CatalogCorrupt", "快照清单损坏或版本不兼容" },
            { "Error.CatalogAccess", "无法访问快照或读取计划，请重新检查清单" },
            { "Error.SnapshotLocked", "快照已锁定" },
            { "Error.SnapshotTargetInvalid", "目标计划无效或没有变化" },
            { "Error.SnapshotPlanChanged", "当前计划已变化，请重新创建快照" },
            { "Error.SnapshotUnconfirmed", "操作结果未确认，请检查快照并回滚" },
            { "Error.SnapshotRejected", "计划或快照未通过校验，已拒绝操作" }
        };

        private static readonly Dictionary<string, string> En = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "App.Title", "PowerDesk · Power Diagnostics" },
            { "App.BrandSubtitle", "Power Diagnostics" },
            { "App.FooterVersion", "On-demand UAC · v{0}" },
            { "App.LangToggle", "中文 / EN" },
            { "App.LangToggleTooltip", "Switch UI language (中文 / English)" },

            { "Common.Unknown", "Unknown" },
            { "Common.Unsupported", "Unsupported" },
            { "Common.None", "None" },
            { "Common.NotCollected", "Not collected or unavailable" },
            { "Common.Loading", "Loading" },
            { "Common.Reading", "Reading" },
            { "Common.Refresh", "Refresh" },
            { "Common.RefreshTooltip", "Refresh system state (F5)" },
            { "Common.UpdatedAt", "{0}" },
            { "Common.ReadAt", "{0}" },
            { "Common.NotRefreshed", "Pending" },

            { "Nav.Overview", "Battery" },
            { "Nav.Sleep", "Sleep Audit" },
            { "Nav.Wake", "Wake & Requests" },
            { "Nav.Policy", "Plans & History" },
            { "Nav.OverviewTooltip", "Battery Overview (Ctrl+1)" },
            { "Nav.SleepTooltip", "Sleep Audit (Ctrl+2)" },
            { "Nav.WakeTooltip", "Wake & Requests (Ctrl+3)" },
            { "Nav.PolicyTooltip", "Plans & History (Ctrl+4)" },

            { "Status.PrivilegeLabel", "Access  " },
            { "Status.DeviceLabel", "Device  " },
            { "Status.DeviceTooltip", "Inferred from system battery detection" },
            { "Status.PlanLabel", "Plan  " },
            { "Privilege.Unknown", "Unknown" },
            { "Privilege.Admin", "Admin" },
            { "Privilege.Standard", "Standard" },
            { "Device.Unknown", "Unknown" },
            { "Device.Laptop", "Laptop" },
            { "Device.Desktop", "Desktop" },

            { "Source.Unknown", "Unknown" },
            { "Source.Ac", "AC Power" },
            { "Source.Battery", "On Battery" },
            { "Source.NoAc", "No AC" },

            { "Overview.StandbyPrefix", "Modern Standby · {0}" },
            { "Overview.StandbyYes", "Yes" },
            { "Overview.StandbyNo", "No" },
            { "Overview.PackSelector", "Switch battery pack" },
            { "Overview.PackItem", "Battery {0}" },
            { "Overview.LabelCharge", "Battery Charge" },
            { "Overview.LabelHealth", "Battery Health" },
            { "Overview.LabelCycles", "Cycle Count" },
            { "Overview.LabelPlan", "Power Plan" },
            { "Overview.BatteryAbsent", "No system battery detected" },
            { "Overview.BatteryNameUnknown", "Battery name unknown" },
            { "Overview.VendorUnknown", "Vendor unknown" },
            { "Overview.NoBattery", "No Battery" },
            { "Overview.PowerCharging", "Charging {0} mW" },
            { "Overview.PowerDischarging", "Discharging {0} mW" },
            { "Overview.PowerLive", "Power {0} mW" },
            { "Overview.PowerFallback", "Power: {0}" },
            { "Overview.CapacityPair", "{0} / {1} mWh" },
            { "Overview.CapacityFallback", "Full / Design: {0}" },
            { "Overview.CapacityTooltip", "Full charge / design capacity" },
            { "Overview.CyclesTooltip", "Shown as unknown when missing or reported as 0" },
            { "Overview.VoltageValue", "Voltage {0} mV" },
            { "Overview.VoltageUnsupported", "Voltage unsupported" },
            { "Overview.VoltageUnknown", "Voltage unknown" },
            { "Overview.TrendTitle", "Full Charge Capacity" },
            { "Overview.TrendSummary", "{0}30 days · by start date · {1} pts" },
            { "Overview.TrendWholeSystem", "System · " },
            { "Overview.ChartEmpty", "No capacity history yet" },
            { "Overview.ChartEmptyDefault", "No capacity history" },
            { "Overview.ChartAbsent", "No battery detected" },
            { "Overview.ChartLoading", "Collecting capacity history…" },
            { "Chart.To", " to " },
            { "Overview.UsageTitle", "Recent Usage" },
            { "Overview.UsageSubtitle", "Active battery time and discharge" },
            { "Overview.Collect", "Collect Battery Report" },
            { "Overview.Collecting", "Collecting…" },
            { "Overview.NoUsageAbsent", "No battery usage on this device" },
            { "Overview.NoUsageEmpty", "No daily usage records yet" },
            { "Overview.DayFormat", "MMM dd" },
            { "Overview.DurationUnknown", "Duration unknown" },
            { "Overview.DurationFormat", "{0}h {1}m" },
            { "Overview.EnergyUnknown", "Discharge unknown" },
            { "Overview.CollectedAt", "Collected {0}" },
            { "Overview.NotCollected", "Not collected" },
            { "Overview.ReportAbsent", "No system battery; report not needed" },
            { "Overview.ReportCollecting", "Collecting battery report…" },
            { "Overview.ReportLast", "{0} · Last {1}" },
            { "Overview.ReportFailed", "Battery report collection failed; retry" },

            { "Badge.Exporting", "Exporting" },
            { "Badge.Authorizing", "Waiting UAC" },
            { "Badge.StaleReview", "Stale" },
            { "Badge.PendingConfirm", "Confirm" },
            { "Badge.PendingRecovery", "Recovery" },
            { "Badge.Check", "Check" },
            { "Badge.Loading", "Loading" },
            { "Badge.Unsupported", "Unsupported" },
            { "Badge.Unknown", "Unknown" },
            { "Badge.NeedsAdmin", "Needs UAC" },
            { "Badge.Live", "Live" },
            { "Badge.ReadOnlyPreview", "Read-only" },
            { "Badge.Collected", "Collected" },

            { "Workflow.PendingRecovery", "Recovery · Check snapshots" },
            { "Workflow.Authorizing", "Waiting for UAC" },
            { "Workflow.DryRun", "Dry-Run · Not applied" },
            { "Workflow.Every5s", "Every 5s" },
            { "Workflow.OnDemand", "On demand" },

            { "Sleep.TimelineTitle", "Sleep Timeline" },
            { "Sleep.TimelineName", "Sleep sessions" },
            { "Sleep.TopTitle", "Top Offenders" },
            { "Sleep.TopTooltip", "Top Offenders · Sorted by active share" },
            { "Sleep.OffendersName", "Session offenders" },
            { "Sleep.EventTitle", "Sleep & Wake Events" },
            { "Sleep.EventTitleMatched", "Events · ±2 min window" },
            { "Sleep.EventsName", "Related sleep events" },
            { "Sleep.StudyButton", "Collect SleepStudy (UAC)" },
            { "Sleep.StudyUnsupported", "No Modern Standby" },
            { "Sleep.StudyRequesting", "Requesting UAC…" },
            { "Sleep.StudyTooltip", "Read-only SleepStudy session capture" },
            { "Sleep.StudyUnsupportedTooltip", "System events remain available" },
            { "Sleep.ExportButton", "Export Report" },
            { "Sleep.Exporting", "Exporting…" },
            { "Sleep.ExportDialogTitle", "Export Redacted Diagnostic Report" },
            { "Sleep.CopyButton", "Copy Summary" },
            { "Sleep.CopyTooltip", "Copy redacted Markdown summary to clipboard" },
            { "Advice.Networking", "Hint: Top offender is Networking. Compare nearby events and review Modern Standby network state on Plans & History." },
            { "Advice.DeviceDriver", "Hint: Top offender is Device/Driver. Check wake-armed devices and power requests on Wake & Requests, and review driver versions." },
            { "Advice.ProcessService", "Hint: Top offender is Process/Service/Activator. Collect power requests to check for matching background blockers." },
            { "Advice.Processor", "Hint: Top offender is Processor. Review nearby system events and background activity for repeated wakeups." },
            { "Advice.GenericBoth", "Hint: Both high drain and low DRIPS flagged. Compare nearby system events and power requests." },
            { "Advice.GenericLowDrips", "Hint: DRIPS is below 80%. Check top offenders and events to see if deep idle was repeatedly interrupted." },
            { "Advice.GenericHighDrain", "Hint: High standby drain (≥1%/hr). Check battery health, top offenders and wake events." },
            { "Sleep.MetricSessions", "Sleep Sessions" },
            { "Sleep.MetricSessionsPending", "Pending" },
            { "Sleep.MetricSessionsS3", "Events only" },
            { "Sleep.MetricSessionsDesc", "Newest first" },
            { "Sleep.MetricHighDrain", "High Drain" },
            { "Sleep.MetricHighDrainDesc", "≥10 min · ≥1%/hr" },
            { "Sleep.MetricLowDrips", "Low DRIPS" },
            { "Sleep.MetricLowDripsDesc", "DRIPS < 80%" },
            { "Sleep.MetricEvents", "System Events" },
            { "Sleep.MetricEventsDesc", "Within last 256" },
            { "Sleep.StatusS3", "Modern Standby unsupported; review system sleep/wake events" },
            { "Sleep.StatusCollected", "Collected {0} · Orange marks flagged sessions" },
            { "Sleep.StatusInitial", "Check system events or approve UAC for sleep drain" },
            { "Sleep.EmptyS3", "Legacy sleep mode · Review system events below" },
            { "Sleep.EmptyNeedStudy", "Collect SleepStudy above to inspect drain and DRIPS residency." },
            { "Sleep.EmptyNone", "No sleep sessions in report. Re-collect after waking." },
            { "Sleep.OffendersSelect", "Select a sleep session" },
            { "Sleep.OffendersNone", "No offenders listed in report" },
            { "Sleep.EventsUnavailable", "Event log unavailable" },
            { "Sleep.EventsNone", "No matching events" },
            { "Sleep.TypeModernStandby", "Modern Standby" },
            { "Sleep.TypeSleep", "Sleep" },
            { "Sleep.TypeConnectedStandby", "Connected Standby" },
            { "Sleep.TypeScreenOff", "Screen Off" },
            { "Sleep.TypeHibernate", "Hibernate" },
            { "Sleep.OffenderDevice", "Device" },
            { "Sleep.OffenderDriver", "Driver" },
            { "Sleep.OffenderProcess", "Process" },
            { "Sleep.OffenderService", "Service" },
            { "Sleep.OffenderProcessor", "Processor" },
            { "Sleep.OffenderNetworking", "Networking" },
            { "Sleep.OffenderActivator", "Activator" },

            { "Wake.RequestsTitle", "Power Requests" },
            { "Wake.RequestsName", "Power requests" },
            { "Wake.RequestsButton", "Collect Requests (UAC)" },
            { "Wake.DevicesTitle", "Wake-Armed Devices" },
            { "Wake.DevicesName", "Wake device list" },
            { "Wake.DisableButton", "Disable Wake" },
            { "Wake.EnableButton", "Restore Wake" },
            { "Wake.EnableTooltip", "Restore wake from a verified PowerDesk snapshot" },
            { "Wake.MetricRequests", "Requests" },
            { "Wake.MetricRequestsPending", "Pending" },
            { "Wake.MetricRequestsCollected", "At {0}" },
            { "Wake.MetricRequestsDesc", "UAC required" },
            { "Wake.MetricSystem", "Keep Awake" },
            { "Wake.MetricDisplay", "Keep Screen On" },
            { "Wake.MetricDevices", "Wake Devices" },
            { "Wake.MetricDevicesDesc", "Armed to wake" },
            { "Wake.StatusPrefix", "Last wake · {0}" },
            { "Wake.StatusEmpty", "No wake history recorded" },
            { "Wake.StatusSourceUnknown", "Source unknown" },
            { "Wake.RequestsEmptyNeed", "Not collected. Approve UAC to inspect sleep or display blockers." },
            { "Wake.RequestsEmptyNone", "No active requests when collected" },
            { "Wake.OwnerProcess", "Process" },
            { "Wake.OwnerService", "Service" },
            { "Wake.OwnerDriver", "Driver" },
            { "Wake.DevicePending", "Recovery" },
            { "Wake.DeviceViewOnly", "View only" },
            { "Wake.DeviceArmed", "Armed" },
            { "Wake.DeviceDisabled", "Disabled" },
            { "Wake.DevicesUnavailable", "Device query unavailable" },
            { "Wake.DevicesEmpty", "No wake-armed devices" },

            { "Policy.PlanTitle", "Power Plan" },
            { "Policy.PlansName", "View power plans" },
            { "Policy.PresetTitle", "Active Preset" },
            { "Policy.PresetsName", "Choose a single preset" },
            { "Policy.PreviewButton", "Preview Diff" },
            { "Policy.HistoryTitle", "Snapshots" },
            { "Policy.HistoryName", "Snapshot history" },
            { "Policy.RollbackButton", "Rollback Snapshot" },
            { "Policy.RollbackTooltip", "Preview rollback scope for the selected snapshot" },
            { "Policy.ActivePrefix", "Active · " },
            { "Policy.StatusActive", "Active · {0}" },
            { "Policy.LabelCpuShort", "Max CPU" },
            { "Policy.LabelUsbShort", "USB Suspend" },
            { "Policy.LabelNetworkShort", "Standby Net" },
            { "Policy.LabelAcSuffix", "{0} · AC" },
            { "Policy.LabelAcTooltip", "{0} · Plugged in (AC)" },
            { "Policy.DcPrefix", "DC   {0}" },
            { "Policy.HistoryUnavailable", "Snapshot catalog unavailable" },
            { "Policy.HistoryEmpty", "No snapshots yet. A backup is saved before writes." },
            { "Policy.ScopeHistoryMissing", "Snapshot catalog unavailable; writes blocked" },
            { "Policy.ScopePending", "Unconfirmed write exists. Recover the pending snapshot first." },
            { "Policy.ScopeDrifted", "Value or timeline disagrees with the last write; check history." },
            { "Policy.ScopeAdminWindow", "Open the main window as a standard user before elevating." },
            { "Policy.ScopePlanUnverified", "Active plan changed or unverified; refresh and retry." },
            { "Policy.ScopeReadOnlyPlan", "View only. Select the active plan to preview presets." },
            { "Policy.ScopeDefault", "AC / DC values above. Each preset changes one setting after backup." },
            { "Policy.RecoveryWrongPlan", "Switch back to the snapshot's power plan and refresh." },
            { "Policy.RecoveryNewerExists", "A newer change exists for this item; restore it first." },
            { "Policy.RecoveryDeviceMissing", "Device cannot be uniquely verified; check and refresh." },
            { "Policy.RecoveryAlreadyOriginal", "Already at original value; cannot restore again." },
            { "Policy.RecoveryExternalChange", "Current value is unknown or changed externally; stopped." },

            { "Setting.Lid", "Lid Action" },
            { "Setting.Lid.0", "Do nothing" },
            { "Setting.Lid.1", "Sleep" },
            { "Setting.Lid.2", "Hibernate" },
            { "Setting.Lid.3", "Shut down" },
            { "Setting.Cpu", "Max Processor State" },
            { "Setting.Usb", "USB Selective Suspend" },
            { "Setting.Usb.0", "Disabled" },
            { "Setting.Usb.1", "Enabled" },
            { "Setting.Network", "Modern Standby Network" },
            { "Setting.Network.0", "Disconnected" },
            { "Setting.Network.1", "Connected" },
            { "Setting.Network.2", "Managed" },
            { "Preset.ScopeAc", "Plugged in (AC)" },
            { "Preset.ScopeDc", "On battery (DC)" },
            { "Diff.Allow", "Allow" },
            { "Diff.Block", "Block" },
            { "Diff.DeviceTitle", "Device wake · {0} (system-wide)" },

            { "Snapshot.Pending", "Recovery" },
            { "Snapshot.Applied", "Applied" },
            { "Snapshot.RolledBack", "Rolled back" },
            { "Snapshot.NotExecuted", "Cancelled" },

            { "Review.TitleApply", "Dry-Run · Confirm Diff" },
            { "Review.TitleRestore", "Dry-Run · Restore Snapshot" },
            { "Review.Approve", "Lock Diff & Authorize (UAC)" },
            { "Review.Approving", "Waiting for admin review…" },
            { "Review.Cancel", "Cancel" },
            { "Review.Hint", "Recheck original value after UAC" },
            { "Review.LinePlan", "Plan  {0}" },
            { "Review.LineDeviceScope", "Affects this device's wake permission across all power plans. Keep another wake method." },
            { "Review.LineSettingScope", "Subgroup  {0}\nSetting  {1}" },
            { "Review.LineApplyNote", "Writes only after admin review. Saves .pow backup and original value first." },
            { "Review.LineSnapshot", "Snapshot  {0}" },
            { "Review.LineInterruptedDevice", "\nIf already at original state, only verifies recovery." },
            { "Review.LineInterruptedSetting", "\nIf the previous restore stopped early, the active plan may be reactivated." },
            { "Review.LineFingerprint", "\nFingerprint  {0}" },
            { "Review.PortableNote", "\nLocation  Portable/user-writable folder (use the Program Files installer for admin ACL protection)" },
            { "Review.NoticeNotWritten", "Not applied · Verify target, scope and original value" },
            { "Review.NoticeStale", "Active plan or access changed. Cancel, refresh and preview again." },
            { "Review.NoticeVerifyFailed", "Cannot verify device or save diff; refresh and retry." },
            { "Review.ClosingWhileAuthorizing", "Complete or cancel authorization first." },

            { "Notice.Inspecting", "Reading system records…" },
            { "Notice.Authorizing", "Waiting for authorization and verification…" },
            { "Notice.VerifiedRestore", "Verified · Original value restored" },
            { "Notice.VerifiedApply", "Verified · Applied; rollback is on Plans & History" },
            { "Notice.Unconfirmed", "Operation unconfirmed; refresh and check snapshots." },
            { "Notice.ExportDialogError", "Cannot pick an export location; retry." },
            { "Notice.Exporting", "Generating redacted report…" },
            { "Notice.Exported", "Redacted report exported · Missing data marked separately" },
            { "Notice.ExportFailed", "Export failed. Check format, permissions and redaction." },
            { "Notice.CopiedSummary", "Copied redacted summary to clipboard" },
            { "Notice.CopyFailed", "Copy failed. Check clipboard access and redaction." },

            { "Confirm.Title", "PowerDesk · Admin Review" },
            { "Confirm.RestoreHeading", "Restore this snapshot?" },
            { "Confirm.ApplyHeading", "Apply the following change?" },
            { "Confirm.Plan", "\nPlan  {0}" },
            { "Confirm.Fingerprint", "\nFingerprint  {0}" },
            { "Confirm.Snapshot", "\nSnapshot  {0}" },
            { "Confirm.BackupHash", "\nBackup SHA-256  {0}" },
            { "Confirm.PortableNote", "\nNote: Running from a portable or user-writable folder. Use the Program Files installer for admin ACL protection." },
            { "Confirm.InterruptedDevice", "If already at original value, only verifies and finishes recovery." },
            { "Confirm.InterruptedSetting", "Will not rewrite if already original. Reactivates active plan if previous restore stopped early." },
            { "Confirm.Normal", "Compare every field with the main window. Cancel if anything differs." },

            { "Event.1", "Wake record" },
            { "Event.42", "Entered sleep" },
            { "Event.107", "Resumed from sleep" },
            { "Event.506", "Entered Modern Standby" },
            { "Event.507", "Exited Modern Standby" },

            { "Diag.Title", "# PowerDesk Redacted Diagnostics" },
            { "Diag.Intro", "Source aliases are valid only inside this report. Timestamps keep timezone; durations are in seconds." },
            { "Diag.Batteries", "Battery Health" },
            { "Diag.Sessions", "Sleep Sessions (negative = drain)" },
            { "Diag.Offenders", "Top Offenders" },
            { "Diag.Requests", "Power Requests" },
            { "Diag.LastWake", "Wake History" },
            { "Diag.Armed", "Wake-Armed Devices" },
            { "Diag.Events", "System Power Events" },

            { "Error.ProbeUnavailable", "Probe unavailable" },
            { "Error.UnauthorizedAction", "Unauthorized elevation action" },
            { "Error.ElevationDenied", "Elevation cancelled or result unverified" },
            { "Error.Conflict", "Original value or device changed; stopped. Refresh to verify." },
            { "Error.RecoveryRequired", "Write result needs verification; recover snapshot on Plans & History." },
            { "Error.Integrity", "Backup or integrity check failed. Check snapshot state." },
            { "Error.MirrorLag", "Change committed, but the public snapshot mirror is temporarily locked; refresh shortly to verify." },
            { "Error.ProcessFailed", "Collection failed or report format unsupported." },
            { "Error.Denied", "Authorization cancelled or unconfirmed; refresh to verify." },
            { "Error.UseReportApi", "Use the report collection API" },
            { "Error.SleepReportTooLarge", "Sleep report too large" },
            { "Error.InvalidReportFile", "Invalid report file" },
            { "Error.ReportTooLarge", "Report too large" },
            { "Error.BatteryTimeout", "Collection timed out; retry" },
            { "Error.BatteryInvalid", "Battery report incomplete or unsupported" },
            { "Error.BatteryTooLarge", "Battery report exceeds size limit" },
            { "Error.Cancelled", "Collection cancelled" },
            { "Error.InvalidCommand", "Invalid command or timeout" },
            { "Error.RunnerFailed", "Process execution, decoding or cleanup failed" },
            { "Error.ProcessTimeout", "Child process or pipe timed out" },
            { "Error.ProcessExitCode", "Child process exited with code {0}" },
            { "Error.ProcessOutputLimit", "Child process output too large" },
            { "Error.ReadBatteryStatus", "Cannot read power status" },
            { "Error.StandbyUnknown", "Standby capability unknown" },
            { "Error.ReadActivePlan", "Cannot read active power plan" },
            { "Error.WmiUnavailable", "Live battery data unavailable" },
            { "Error.TxRecovery", "Unconfirmed write exists; review and recover first" },
            { "Error.TxConflict", "Plan, device or original value changed; stopped" },
            { "Error.TxDenied", "Operation not confirmed" },
            { "Error.TxIntegrity", "Snapshot, backup or authorization check failed; stopped" },
            { "Error.CatalogCorrupt", "Snapshot catalog corrupted or incompatible" },
            { "Error.CatalogAccess", "Cannot access snapshot catalog or read active plan" },
            { "Error.SnapshotLocked", "Snapshot is already locked" },
            { "Error.SnapshotTargetInvalid", "Target plan is invalid or unchanged" },
            { "Error.SnapshotPlanChanged", "Active plan changed; create a new snapshot" },
            { "Error.SnapshotUnconfirmed", "Operation unconfirmed; inspect snapshot and roll back" },
            { "Error.SnapshotRejected", "Plan or snapshot failed verification; rejected" }
        };

        internal static AppLanguage Current
        {
            get { return (AppLanguage)System.Threading.Thread.VolatileRead(ref current); }
        }

        internal static AppLanguage DefaultForCulture(CultureInfo culture)
        {
            if (culture == null) return AppLanguage.EnUs;
            return culture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ?
                AppLanguage.ZhCn : AppLanguage.EnUs;
        }

        internal static string DefaultConfigPath()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(local)) return null;
            return Path.Combine(local, "PowerDesk", "language.cfg");
        }

        internal static AppLanguage LoadLanguage(string path, CultureInfo fallbackCulture)
        {
            AppLanguage fallback = DefaultForCulture(fallbackCulture);
            if (string.IsNullOrWhiteSpace(path)) return fallback;
            try
            {
                if (!File.Exists(path)) return fallback;
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return fallback;
                using (FileStream file = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                {
                    if (file.Length <= 0 || file.Length > MaxConfigBytes) return fallback;
                    byte[] bytes = new byte[(int)file.Length];
                    int offset = 0;
                    while (offset < bytes.Length)
                    {
                        int read = file.Read(bytes, offset, bytes.Length - offset);
                        if (read <= 0) break;
                        offset += read;
                    }
                    string raw = new UTF8Encoding(false, true).GetString(bytes, 0, offset).Trim('\uFEFF').Trim();
                    if (string.Equals(raw, "zh-CN", StringComparison.Ordinal)) return AppLanguage.ZhCn;
                    if (string.Equals(raw, "en-US", StringComparison.Ordinal)) return AppLanguage.EnUs;
                    return fallback;
                }
            }
            catch (Exception) { return fallback; }
        }

        internal static bool SaveLanguage(string path, AppLanguage language)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string temp = null;
            try
            {
                string directory = Path.GetDirectoryName(path);
                if (string.IsNullOrWhiteSpace(directory)) return false;
                Directory.CreateDirectory(directory);
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) return false;
                if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
                string value = language == AppLanguage.ZhCn ? "zh-CN\n" : "en-US\n";
                byte[] bytes = new UTF8Encoding(false).GetBytes(value);
                temp = Path.Combine(directory, ".lang-" + Guid.NewGuid().ToString("N") + ".tmp");
                using (FileStream file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(bytes, 0, bytes.Length);
                    file.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
                temp = null;
                return true;
            }
            catch (Exception) { return false; }
            finally
            {
                try { if (temp != null && File.Exists(temp)) File.Delete(temp); }
                catch (Exception) { }
            }
        }

        internal static void Initialize()
        {
            AppLanguage detected = LoadLanguage(DefaultConfigPath(), CultureInfo.CurrentUICulture);
            System.Threading.Thread.VolatileWrite(ref current, (int)detected);
        }

        internal static void SetLanguage(AppLanguage language, bool persist)
        {
            AppLanguage valid = language == AppLanguage.EnUs ? AppLanguage.EnUs : AppLanguage.ZhCn;
            System.Threading.Thread.VolatileWrite(ref current, (int)valid);
            if (persist) SaveLanguage(DefaultConfigPath(), valid);
        }

        internal static string Get(string key)
        {
            return Get(Current, key);
        }

        internal static string Get(AppLanguage language, string key)
        {
            Dictionary<string, string> table = language == AppLanguage.EnUs ? En : Zh;
            string value;
            if (table.TryGetValue(key, out value)) return value;
            if (Zh.TryGetValue(key, out value)) return value;
            return key;
        }

        internal static string Format(string key, params object[] args)
        {
            return string.Format(CultureInfo.InvariantCulture, Get(key), args);
        }

        internal static ICollection<string> Keys(AppLanguage language)
        {
            return (language == AppLanguage.EnUs ? En : Zh).Keys;
        }
    }
}
