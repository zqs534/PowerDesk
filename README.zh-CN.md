# PowerDesk 电源管家

[English](README.md) · **简体中文** · [发布验收清单](docs/RELEASE_CHECKLIST.md) · [MIT 许可](LICENSE)

合盖一夜，电量少了一截。用 PowerDesk 查清电脑何时醒过、哪些设备和进程还在活动，改过的设置也能从快照恢复。

![睡眠审计，按会话对照掉电量、深度省电占比、活跃来源和唤醒事件](docs/images/sleep.png)

图中使用夹具数据。选中的两小时里，电量下降了 2.5%，深度省电时间占 75%。点选这行，就能对照下方的活跃来源和附近的系统事件。某个设备在这段时间活跃，只能作为排查线索。

## 开始使用

**[PowerDesk v0.1.1](https://github.com/zqs534/PowerDesk/releases/tag/v0.1.1)** · [便携版 EXE](https://github.com/zqs534/PowerDesk/releases/download/v0.1.1/PowerDesk.exe) · [安装包](https://github.com/zqs534/PowerDesk/releases/download/v0.1.1/PowerDesk-Setup-0.1.1.exe) · [SHA-256 校验和](https://github.com/zqs534/PowerDesk/releases/download/v0.1.1/SHA256SUMS.txt)

适用于安装了 .NET Framework 4.8 或更高版本的 Windows 10 / 11。界面使用简体中文，命令解析兼容中英文 Windows。无需额外运行库、常驻服务、开发 SDK 或 NuGet 还原。

两个程序均未签名。运行或批准提权前，请先核实来源，并用 `SHA256SUMS.txt` 核对下载文件。便携版已内嵌 WPF 界面和 MIT 许可，单独复制 EXE 即可运行。如需安装到受管理员 ACL 保护的 `%ProgramFiles%\PowerDesk` 目录，请先关闭 PowerDesk 再运行安装包。

有源码时，在项目根目录打开普通权限 PowerShell。

```powershell
.\build.ps1
.\dist\PowerDesk.exe
```

如需静默安装，在下载目录中执行以下命令。

```powershell
.\PowerDesk-Setup-0.1.1.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-
```

打包与卸载步骤见[发布清单](docs/RELEASE_CHECKLIST.md)。

## 从哪里开始排查

| 页面 | 可以核对什么 |
| --- | --- |
| [总览与电池](docs/images/shell.png) | 按电池查看功率、电压、循环次数和健康度。对照设计容量、满充容量和整机近 30 天的容量趋势。 |
| [睡眠审计](docs/images/sleep.png) | 逐次查看睡眠时间、掉电量、深度省电占比（DRIPS）、活跃来源和关联系统事件。传统 S3 机器可用事件记录排查。 |
| [防睡与唤醒](docs/images/wake.png) | 对照上次唤醒来源、允许唤醒的外设和六类防睡请求。可禁用名称唯一、系统可核实的设备唤醒，也能恢复在本工具中禁用的设备。 |
| [策略与快照](docs/images/policy.png) | 分别查看各计划接电和用电池时的设置。当前计划可单项预览 CPU 上限 80% 或 100%、合盖睡眠、启用 USB 选择性暂停。现代待机联网仅供查看。 |

实时读数每 5 秒刷新。健康度按满充容量除以设计容量计算，最高显示 100%。[驱动不提供循环次数](https://learn.microsoft.com/en-us/windows/win32/power/battery-information-str)时也可能返回 0，因此零值显示为“未知”。相对容量不标成 mWh。多电池可切换查看实时读数，历史趋势和每日用量按整机统计。

睡眠页用橙色标出值得检查的会话。持续至少 10 分钟、平均每小时掉电达到 1% 时标记异常掉电。DRIPS 低于 80% 会单独标记。两项都是筛查阈值。

## 哪些操作会请求授权

启动、刷新、电池报告、查看电源计划、读取唤醒设备和系统事件都使用当前权限。点击采集 [SleepStudy 睡眠报告](https://learn.microsoft.com/en-us/windows-hardware/design/device-experiences/modern-standby-sleepstudy)或[防睡请求](https://learn.microsoft.com/en-us/windows-hardware/design/device-experiences/powercfg-command-line-options)时才会请求对应的只读授权。

**安装版与便携版的目录信任边界**：安装版使用 `PrivilegesRequired=admin` 部署到 `%ProgramFiles%\PowerDesk`，由管理员 ACL 保护，可防止同账户低权限进程替换 `PowerDesk.exe` 或在同目录投放 `PowerDesk.exe.config`。便携版仍可放在任意目录直接运行，但在普通用户可写目录发起提权写操作时，同账户低权限进程具备修改该目录文件的能力；此时预览面板和管理员复核弹窗都会明确提示当前处于便携/用户可写目录。

修改设置前，先看[差异预览](docs/images/review.png)，核对影响范围和原值，再锁定差异并授权。提权进程会独立读取活动计划、目标和系统原值。请在管理员窗口再次核对目标、变化方向、数值和指纹。**任何一项不符都应取消。** 普通用户可编辑的预览或回执无法授予写入权限。

写入前先导出活动计划 `.pow`，保存原值和中间状态。写入后回读核实。恢复时核验备份哈希，只还原本次更改的参数或设备开关。卸载会保留 `%ProgramFiles%\PowerDesk.Snapshots.v2` 下的恢复资料。

遇到中断或结果不明，程序会阻止新写入。请进入“策略与快照”，选择标有“待恢复”的记录核对。若上次回滚在写回原值后中断，确认恢复时可能需要重新激活当前计划。程序不会重复写入已恢复的值。若当前值既非原值也非目标值，保留快照，先查明外部变动的原因。

## 导出诊断

在睡眠页选择“导出脱敏诊断报告”，可保存 Markdown 或 JSON。报告汇总已采集的电池、睡眠、防睡请求、唤醒和事件数据，区分未采集和无记录。名称替换为仅在本报告中有效的编号，原始 XML、路径、请求原因和事件正文均不导出。时间和时区仍会保留，分享前请先检查。

## 数据流和授权边界

```mermaid
flowchart TD
    UI["WPF 普通权限窗口"] --> Read["Windows API、WMI、powercfg 和系统事件"]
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

脚本用系统 .NET Framework 的 C# 5 编译器重新构建，编译警告视为错误。解析、模拟写入和离屏 WPF 检查均不请求 UAC。自测程序不含真实写入目标。另行运行 `.\dist\PowerDesk.SelfTest.exe --inspect` 或 `--probe` 可执行本机只读探测。

本地和 [GitHub 托管 Windows 环境](https://github.com/zqs534/PowerDesk/actions/workflows/ci.yml)均通过 **137/137** 项测试。本地构建的 `PowerDesk.exe` 为 **203,264 字节**。四个页面和确认面板覆盖两种窗口尺寸、100% / 125% / 150% 缩放。真实 UAC、系统变更、回滚和安装卸载仍需人工验收。

[变更记录](CHANGELOG.md) · [开发约定](AGENTS.md) · [人工验收与 WinGet 提交](docs/RELEASE_CHECKLIST.md)
