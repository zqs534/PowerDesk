# PowerDesk 电源管家

[![Windows CI](https://github.com/zqs534/PowerDesk/actions/workflows/ci.yml/badge.svg)](https://github.com/zqs534/PowerDesk/actions/workflows/ci.yml)
[![Latest Release](https://img.shields.io/github/v/release/zqs534/PowerDesk?display_name=tag&color=08786D)](https://github.com/zqs534/PowerDesk/releases/latest)
[![License: MIT](https://img.shields.io/badge/License-MIT-08786D)](LICENSE)
[![Windows 10 / 11 (.NET 4.8+)](https://img.shields.io/badge/Windows-10%20%2F%2011%20(.NET%204.8%2B)-142C3B)](#开始使用)

[English](README.md) · **简体中文** · [安全政策](SECURITY.md) · [隐私声明](PRIVACY.md) · [发布验收清单](docs/RELEASE_CHECKLIST.md) · [MIT 许可](LICENSE)

合盖一夜，电量少了一截。用 PowerDesk 查清电脑何时醒过、哪些设备和进程还在活动，改过的设置也能从快照恢复。

- **约 256 KB、零依赖**：纯系统 .NET Framework 4.x / WPF 单文件可执行程序，无 NuGet 包、无常驻服务、无需额外运行库。
- **中/英文双语一键切换（`中文 / EN`）**：首次启动按系统显示语言自动匹配（中文系统默认 `zh-CN`，其余默认 `en-US`），顶部按钮即时无闪烁切换并轻量持久化偏好（配置损坏自动回退）。
- **按需 UAC 与安全回滚**：主程序保持 `asInvoker`，写前自动备份 `.pow` 并在提权窗口二次核对指纹，只还原受影响的单项参数或设备开关。

![睡眠审计（中文界面），按会话对照掉电量、深度省电占比、活跃来源和唤醒事件](docs/images/sleep.png)

*图中使用无敏感信息的夹具数据。选中的两小时里，电量下降了 2.5%，深度省电时间占 75%。点选该行即可对照下方活跃来源和附近系统事件；活跃记录仅作排查线索，不能单独证明因果。*

## 开始使用

**[PowerDesk v0.2.1](https://github.com/zqs534/PowerDesk/releases/tag/v0.2.1)** · [便携版 EXE](https://github.com/zqs534/PowerDesk/releases/download/v0.2.1/PowerDesk.exe) · [安装包](https://github.com/zqs534/PowerDesk/releases/download/v0.2.1/PowerDesk-Setup-0.2.1.exe) · [SHA-256 校验和](https://github.com/zqs534/PowerDesk/releases/download/v0.2.1/SHA256SUMS.txt)

适用于安装了 .NET Framework 4.8 或更高版本的 Windows 10 / 11。界面支持**简体中文**与**英文**一键切换（点击顶部 **`中文 / EN`**），命令解析兼容中英文 Windows 输出。

两个程序均未签名。运行或批准提权前，请先核实来源，并用 `SHA256SUMS.txt` 核对下载文件。便携版已内嵌 WPF 界面和 MIT 许可，单独复制 EXE 即可运行。如需安装到受管理员 ACL 保护的 `%ProgramFiles%\PowerDesk` 目录，请先关闭 PowerDesk 再运行安装包。

有源码时，在项目根目录打开普通权限 PowerShell：

```powershell
.\build.ps1
.\dist\PowerDesk.exe
```

如需静默安装，在下载目录执行：

```powershell
.\PowerDesk-Setup-0.2.1.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-
```

打包与卸载步骤见[发布清单](docs/RELEASE_CHECKLIST.md)。

## 四个核心页面

| 页面 | 预览 | 可以核对什么 |
| --- | --- | --- |
| **总览与电池** | ![总览与电池](docs/images/shell.png) | 按电池查看功率、电压、循环次数和健康度。对照设计容量、满充容量和整机近 30 天的容量趋势。 |
| **睡眠审计** | ![睡眠审计](docs/images/sleep.png) | 逐次查看睡眠时间、掉电量、深度省电占比（DRIPS）、活跃来源和关联系统事件。传统 S3 机器可用事件记录排查。 |
| **防睡与唤醒** | ![防睡与唤醒](docs/images/wake.png) | 对照上次唤醒来源、允许唤醒的外设和六类防睡请求。可禁用名称唯一、系统可核实的设备唤醒，也能恢复在本工具中禁用的设备。 |
| **策略与快照** | ![策略与快照](docs/images/policy.png) | 分别查看各计划接电和用电池时的设置。当前计划可单项预览 CPU 上限 80% 或 100%、合盖睡眠、启用 USB 选择性暂停。现代待机联网仅供查看。 |

实时读数每 5 秒刷新。健康度按满充容量除以设计容量计算，最高显示 100%。[驱动不提供循环次数](https://learn.microsoft.com/en-us/windows/win32/power/battery-information-str)时也可能返回 0，因此零值显示为“未知”。相对容量不标成 mWh。多电池可切换查看实时读数，历史趋势和每日用量按整机统计。

睡眠页用橙色标出值得检查的会话：持续至少 10 分钟、平均每小时掉电达到 1% 时标记异常掉电；DRIPS 低于 80% 会单独标记。两项均为筛查阈值。

## 哪些操作会请求授权

启动、刷新、电池报告、查看电源计划、读取唤醒设备和系统事件都使用当前权限。点击采集 [SleepStudy 睡眠报告](https://learn.microsoft.com/en-us/windows-hardware/design/device-experiences/modern-standby-sleepstudy)或[防睡请求](https://learn.microsoft.com/en-us/windows-hardware/design/device-experiences/powercfg-command-line-options)时才会请求对应的只读授权。

**安装版与便携版的目录信任边界**：安装版使用 `PrivilegesRequired=admin` 部署到 `%ProgramFiles%\PowerDesk`，由管理员 ACL 保护，可防止同账户低权限进程替换 `PowerDesk.exe` 或在同目录投放 `PowerDesk.exe.config`。便携版仍可放在任意目录直接运行，但在普通用户可写目录发起提权写操作时，同账户低权限进程具备修改该目录文件的能力；此时预览面板和管理员复核弹窗都会明确提示当前处于便携/用户可写目录。

修改设置前，先看下方差异预览，核对影响范围和原值，再锁定差异并授权。提权进程会独立读取活动计划、目标和系统原值。请在管理员窗口再次核对目标、变化方向、数值和指纹。**任何一项不符都应取消。** 普通用户可编辑的预览或回执无法授予写入权限。

![Dry-Run 差异确认预览](docs/images/review.png)

写入前先导出活动计划 `.pow`，保存原值和中间状态。写入后回读核实。恢复时核验备份哈希，只还原本次更改的参数或设备开关。卸载会保留 `%ProgramFiles%\PowerDesk.Snapshots.v2` 下的恢复资料。

遇到中断或结果不明，程序会阻止新写入。请进入“策略与快照”，选择标有“待恢复”的记录核对。若上次回滚在写回原值后中断，确认恢复时可能需要重新激活当前计划。程序不会重复写入已恢复的值。若当前值既非原值也非目标值，保留快照，先查明外部变动的原因。

## 导出诊断

在睡眠页点击“复制脱敏摘要”可直接将脱敏 Markdown 写入剪贴板（便于贴到论坛或 GitHub Issue），也可选择“导出脱敏报告”保存 Markdown 或 JSON。报告汇总已采集的电池、睡眠、防睡请求、唤醒和事件数据，区分未采集和无记录。名称替换为仅在本报告中有效的编号，原始 XML、路径、请求原因和事件正文均不导出。时间和时区仍会保留，分享前请先检查。

## 数据流和授权边界

```mermaid
flowchart TD
    UI["WPF 普通权限窗口 · 中文 / EN"] --> Read["Windows API、WMI、powercfg 和系统事件"]
    Read --> Models["强类型结果与有上限的 TextReader 解析"]
    Models --> UI
    Models --> Privacy["Redactor 脱敏"] --> File["Markdown 或 JSON"]
    UI --> Review["预览并锁定差异"] --> Broker["ElevationBroker 按需请求 UAC"]
    UI -->|睡眠或防睡采集| Broker
    Broker -->|只读| Models
    Broker -->|独立复核及再次确认| Snap["SnapshotManager"]
    Snap --> Store["受保护的历史与 .pow 备份"]
    Snap --> Target["单项写入、回读与恢复"]
```

## 验证

```powershell
.\tests\FixtureChecks.ps1
```

脚本用系统 .NET Framework 的 C# 5 编译器重新构建，编译警告视为错误。解析、本地化字典一致性、模拟写入和双语离屏 WPF 检查均不请求 UAC。自测程序不含真实写入目标。另行运行 `.\dist\PowerDesk.SelfTest.exe --inspect` 或 `--probe` 可执行本机只读探测。

当前分支最新本地验证通过 **154/154** 项测试（`7` 项构建/打包/工作流/README/静默演练/发版说明门禁 + `127` 项无界面自测 + `20` 项双语离屏 WPF 与并发取消校验，覆盖两种窗口尺寸及 100% / 125% / 150% 缩放）。托管环境状态见 [GitHub Actions CI](https://github.com/zqs534/PowerDesk/actions/workflows/ci.yml)。已完成本机 Windows 实测验收（标准权限启动与双语切换、UAC 采集、策略修改与一键回滚、管理员安装/卸载保留恢复目录）。两个可执行文件仍未签名，运行或批准提权前请核对 `SHA256SUMS.txt`。

[变更记录](CHANGELOG.md) · [开发约定](AGENTS.md) · [人工验收与 WinGet 提交](docs/RELEASE_CHECKLIST.md)
