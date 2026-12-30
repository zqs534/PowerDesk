# PowerDesk 发布验收清单

用于 v0.1.1 候选版。以下复选框须由验收人根据本次构建填写。不要把模拟回滚、离屏截图或本地演练记为实机通过。

## 1. 核对构建

- [ ] 用普通权限打开 Windows PowerShell，运行下列命令。确认编译零警告，所有检查均通过，任务管理器中没有遗留的报告子进程。保留失败记录。
- [ ] 核对 `AssemblyInfo.cs`、`app.manifest`、`installer/PowerDesk.iss`、界面版本和 `CHANGELOG.md`。程序集版本应等于三段版本号再加 `.0`。正式发布前将日志中的 unreleased 改为发布日期。
- [ ] 检查 `artifacts` 中四页和 Dry-Run 的两种窗口尺寸、100% / 125% / 150% 截图。发布图片只用夹具输出。在实际多显示器之间拖动窗口，检查缩放、键盘导航、滚动条、焦点和长名称提示。

```powershell
.\build.ps1
.\tests\FixtureChecks.ps1
.\dist\PowerDesk.SelfTest.exe --inspect
.\dist\PowerDesk.SelfTest.exe --probe
```

前两项不依赖本机电池、事件历史或管理员权限。后两项是本机只读探测。带电池且 WMI 可用时，可另跑 `powershell.exe -NoProfile -STA -File .\tests\ShellChecks.ps1 -Live`。不要把本机原始报告、用户目录、标识符或管理员快照上传到公开工单。

## 2. 本机手动验收 UAC

操作人从普通权限启动 `PowerDesk.exe`，先核实来源和文件完整性。仅在允许更改的测试机上做写入，保留备用唤醒方式和系统还原手段。任何一步与预览不符都应取消。不要手动调用提升权限的内部入口。

- [ ] **启动和只读数据**。启动、刷新、切页均无 UAC。核对活动计划、AC / DC 值、最近唤醒、已启用设备及系统事件。无电池和事件日志拒绝访问时，检查未知或不可用提示。
- [ ] **拒绝授权**。分别取消睡眠报告、防睡请求和写入的 UAC。拒绝后不得提示成功。重新读取当前状态，确认没有电源或唤醒变更。
- [ ] **授权只读报告**。支持现代待机的机器实际睡眠并唤醒后，点击“授权采集睡眠报告 (UAC)”。检查时间、掉电、DRIPS、主要活跃来源和关联事件。S3 机器检查事件降级。点击“采集防睡请求 (UAC)”，检查空分类及实际驱动或进程。成功和失败后均检查临时 XML 已清理。
- [ ] **诊断导出**。保存 Markdown 和 JSON，检查无用户名、主机名、设备原名、SSID、路径、原始 XML 或事件正文。核对空集合与未采集的区别。时间与时区仍会保留，分享前检查是否适合公开。
- [ ] **仅预览**。记下当前计划 GUID 和一个可用参数的 AC / DC 原值。选择单项预设，点击“预览差异”。核对范围、方向、原值和目标值。取消后应无 UAC、无系统变更。
- [ ] **管理员复核**。再次预览并锁定。批准 Windows 授权后，逐项核对第二个窗口的目标、计划和差异指纹，确认能看到快照编号和备份 SHA-256。先选择“否”。核实未修改设置，即使历史中留下“未执行”记录也不得重放。
- [ ] **电源策略闭环**。重新预览后确认一个可恢复的 CPU 上限。检查历史“已应用”、当前值、另一供电模式和其他设置。重启应用，从“历史快照”选择“回滚到修改前快照”，再次核对授权和指纹，确认回读返回原值且记录已回滚。仅恢复该项，避免覆盖其他设置。
- [ ] **设备闭环**。选一台非必要、名称唯一的外设，确认另有唤醒手段。禁用后用 `powercfg /devicequery wake_armed` 复核，重新启动应用，再从列表恢复并复核。不要对唯一键盘、远程维护依赖的网卡做此测试。重名、离线或设备清单不一致时应阻止操作。
- [ ] **漂移与恢复**。只在可丢弃的测试环境验证。活动计划切换、设备消失或管理员复核时读数变化后应拒绝旧预览。执行中断后只允许核查和恢复，不能新建快照绕过。遇到第三个值、备份损坏或权限异常时停止，保留现场并记录状态。不要删除、编辑或替换受保护的历史。
- [ ] **回滚中断**。若电源选项已写回原值，但尚未[重新激活当前计划](https://learn.microsoft.com/en-us/windows/win32/api/powersetting/nf-powersetting-powerwritedcvalueindex)，应保持待恢复。核对确认窗口中的提示。恢复时无需重写原值，激活和回读都成功后才能显示已回滚。设备唤醒恢复无需激活电源计划。

备份位于 `%ProgramFiles%\PowerDesk.Snapshots.v2\Private`。每个更改都有活动计划的 `.pow` 和受保护的原值记录。恢复时核验备份并按记录恢复单项或设备开关。请勿将整份计划强制导入正在使用的系统。

## 3. 构建和验证安装包

[Inno Setup 6.7.4](https://github.com/jrsoftware/issrc/releases/tag/is-6_7_4) 仅用于打包。以下示例假设 `ISCC.exe` 位于常见安装目录。使用与本次发行匹配的标签。

```powershell
$compiler = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'
.\installer\Package.ps1 -Tag v0.1.1 -Compiler $compiler
.\installer\Package.ps1 -Tag v0.1.1 -VerifyOnly
Get-Content .\dist\SHA256SUMS.txt
```

- [ ] 检查 `dist` 的 `PowerDesk.exe`、`PowerDesk-Setup-0.1.1.exe` 和 `SHA256SUMS.txt`。绝不分发 SelfTest、CI 启动器、原始探测或快照。再编译后需重新打包并计算哈希。签名时先签主程序再打包，最后签安装包、重算两行 SHA-256 并复核。记录签名状态。
- [ ] 在一次性 Windows 环境，通过 UAC 交互安装，确认开始菜单、版本号和“已安装的应用”。核对应用默认位于 `%ProgramFiles%\PowerDesk`（受管理员 ACL 保护），无系统服务、开机启动或安装后自动执行。确认机器缺少 .NET Framework 4.8 时清楚提示并停止。
- [ ] 关闭应用，在测试环境按下列[静默参数](https://jrsoftware.org/ishelp/topic_setupcmdline.htm)安装或覆盖升级，确认退出码为零、只存在一条卸载记录。通过系统卸载入口或实际生成的 `unins*.exe` 加 `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART` 卸载。核对程序、许可、快捷方式和卸载记录已清除，用户导出与受保护的恢复资料未被删除。

```powershell
$p = Start-Process -FilePath .\dist\PowerDesk-Setup-0.1.1.exe -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-' -WindowStyle Hidden -Wait -PassThru
if ($p.ExitCode -ne 0) { throw 'Setup failed' }
```

## 4. 发布前复查

- [ ] 在 [Windows 托管运行器](https://docs.github.com/en/actions/reference/runners/github-hosted-runners) 上确认 `ci.yml` 通过。引导器使用[受限令牌](https://learn.microsoft.com/en-us/windows/win32/api/securitybaseapi/nf-securitybaseapi-createrestrictedtoken)启动固定脚本。检查日志中存在 `Standard token verified.` 和 `Checked release payload.`。
- [ ] 授权发布后使用形如 `v0.1.1` 的正式标签。`release.yml` 校验标签和构建版本，仅上传工作流产物。复核触发修订、哈希及其对应的二进制。工作流无发布写权限。
- [ ] 确认人工验收和独立发布授权后，再创建正式发布、附上三份文件和变更说明。下载发布页上的实际文件重验哈希。校验和只能发现内容变化，仍须核对发布者身份。

## 5. WinGet 社区仓库

1. 等待安装包有稳定、公开、带版本的 HTTPS 下载地址。在 [WinGetCreate](https://learn.microsoft.com/en-us/windows/package-manager/package/wingetcreate) 运行 `wingetcreate new`，使用最终安装包 URL。生成阶段先拒绝自动提交。
2. 检查唯一的 `Publisher.PowerDesk` 包标识、发布者、许可证、项目地址、版本、实际安装器架构与签名。用真实发布者替换示意名称。按照[清单格式](https://learn.microsoft.com/en-us/windows/package-manager/package/manifest)填写 `InstallerType: inno`、`Scope: machine` 和安装包的 `InstallerSha256`。以安装器和实际卸载记录为准，不能从 AnyCPU 猜测架构或产品代码。
3. 用 `winget validate --manifest <清单目录>` 校验。仅在允许本地清单的测试机运行 `winget install --manifest <清单目录> --silent`，核对升级、检测与卸载，或使用社区仓库的 Sandbox 测试脚本。
4. 获得提交授权后，按[微软提交流程](https://learn.microsoft.com/en-us/windows/package-manager/package/repository)向 `microsoft/winget-pkgs` 提交清单 PR。通过自动校验和人工审核后再验证 `winget show --id <真实标识> --exact`。确认可用前不要在 README 中宣称已经上架。
