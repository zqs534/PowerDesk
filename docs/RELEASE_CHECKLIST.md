# PowerDesk 发布验收清单

用于 v0.2.0 发布准备（当前源码基线版本仍保持 `v0.1.1`，待人工验收通过后再升版打 Tag）。以下复选框须由验收人根据实际运行结果填写。不要把模拟回滚、离屏截图或托管演练记为实机通过。

## 1. 5 分钟本机人工 UAC 验收清单

请在允许变更电源策略的 Windows 10/11 测试机上，从**普通权限**启动 `PowerDesk.exe`，按顺序执行以下 5 步（任何一步与预览不符都应立即取消）：

- [ ] **第 1 步 · 标准启动与无提权体验（~1 min）**：启动、刷新、切页均不弹 UAC。点击顶部 `中文 / EN` 一键切换中/英文界面（确认重启后偏好持久化）；试用 `Ctrl+1..4` 切页、`F5` 刷新、`Esc` 取消预览；在睡眠页点击“复制脱敏摘要”/“Copy Summary”并导出 Markdown/JSON，确认剪贴板和导出文件均无用户名、主机名、Wi-Fi SSID、用户路径、原始 XML 或事件正文。
- [ ] **第 2 步 · UAC 采集真实 SleepStudy 与 `/requests`（~1 min）**：先各取消一次 UAC，确认不报错为成功且无副作用。随后授权采集真实 SleepStudy（支持现代待机机器）与防睡请求，核对异常会话（高掉电 / `DRIPS < 80%`）是否显示基于事实的排查提示；S3 机器确认事件视图正常降级。采集完成后确认临时目录无残留 XML。
- [ ] **第 3 步 · 试改活动计划 CPU 上限 80% 与受保护快照核查（~1 min）**：在“策略与快照”选中标记为“当前”的活动计划，选择 `使用电池 DC · 最大处理器状态 80%`（或 AC 80%），点击“预览差异”。核对便携目录运行时的安全提示（若在用户可写目录运行），锁定差异并批准 UAC；在管理员复核窗口逐项核对计划 GUID、数值方向、差异指纹与备份 SHA-256 后点击“是”。检查 `%ProgramFiles%\PowerDesk.Snapshots.v2\Private` 下已生成受管理员 ACL 保护的 `.pow` 与权威清单，确认界面回读当前值为 `80%`。
- [ ] **第 4 步 · 一键回滚验证（~1 min）**：在“历史快照”选中刚才的记录，点击“回滚到修改前快照”，再次批准 UAC 并在管理员窗口核对恢复方向（`80% → 100%`）与指纹；确认回读恢复为 `100%`，记录状态变为“已回滚”。
- [ ] **第 5 步 · 管理员安装包安装与卸载（~1 min）**：关闭 PowerDesk，运行 `PowerDesk-Setup-<版本>.exe` 完成管理员安装，确认默认部署至 `%ProgramFiles%\PowerDesk`（受管理员 ACL 保护）且再次预览时便携目录警告消失。通过系统“已安装的应用”或 `unins*.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART` 卸载，核对程序、许可、开始菜单快捷方式和卸载记录已清除，且 `%ProgramFiles%\PowerDesk.Snapshots.v2` 下的恢复数据完好保留。

## 2. 完整深度验收项

### 2.1 核对构建与本机只读探测

- [ ] 用普通权限打开 Windows PowerShell 运行以下命令，确认编译零警告、全部断言通过、无遗留报告子进程：
- [ ] 核对 `src/Interop/AssemblyInfo.cs`、`app.manifest`、`installer/PowerDesk.iss`、`src/UI/MainWindow.xaml` 与 `CHANGELOG.md` 版本一致。

```powershell
.\build.ps1
.\tests\FixtureChecks.ps1
.\dist\PowerDesk.SelfTest.exe --inspect
.\dist\PowerDesk.SelfTest.exe --probe
```

前两项不依赖本机电池、事件历史或管理员权限。后两项为本机只读探测。带电池且 WMI 可用时，可另跑 `powershell.exe -NoProfile -STA -File .\tests\ShellChecks.ps1 -Live`。不要把本机原始报告、用户目录、标识符或管理员快照上传到公开工单。

### 2.2 进阶 UAC 与异常恢复验收

- [ ] **管理员复核拒绝路径**：在管理员复核弹窗点击“否”，核实未修改系统设置，即使留存“未执行”记录也不得重放。
- [ ] **设备唤醒闭环**：选一台非必要、名称唯一且有备用唤醒方式的外设，禁用唤醒后用 `powercfg /devicequery wake_armed` 复核，重启应用后再从列表恢复并复核。不要对唯一键盘或远程维护依赖网卡操作。
- [ ] **漂移与中断恢复**：仅在可丢弃测试环境验证。活动计划切换、设备消失或管理员复核时读数变化应拒绝旧预览；写入中断进入“待恢复”后只允许核查和恢复，遇到第三个值或备份损坏时停止并保留现场。
- [ ] **回滚中断**：若电源选项已写回原值但尚未重新激活当前计划，确认恢复时无需重写原值，激活与回读均成功后才标记为“已回滚”。

备份位于 `%ProgramFiles%\PowerDesk.Snapshots.v2\Private`。请勿将整份 `.pow` 强制导入正在使用的系统，也不要手动编辑受保护的历史文件。

### 2.3 构建与 CI 复核

- [ ] 在 [GitHub Actions Windows CI](https://github.com/zqs534/PowerDesk/actions/workflows/ci.yml) 上确认构建、测试、受限令牌打包（`Standard token verified.` / `Checked release payload.`）及托管环境专用安装器静默演练（`.github/scripts/Smoke-Installer.ps1`）全部通过。该脚本在非 GitHub 托管运行器上会直接 Fail-Closed 拒绝执行，不会污染开发者本机。
- [ ] 检查本地安装包打包输出（需 [Inno Setup 6.7.4](https://github.com/jrsoftware/issrc/releases/tag/is-6_7_4)）：

```powershell
$compiler = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'
.\installer\Package.ps1 -Tag v0.1.1 -Compiler $compiler
.\installer\Package.ps1 -Tag v0.1.1 -VerifyOnly
Get-Content .\dist\SHA256SUMS.txt
```

## 3. v0.2.0 发版与 Winget (`zqs534.PowerDesk`) 提交命令模板

> 仅在完成第 1、2 节本机人工 UAC 验收并决定正式发版后执行以下操作。

### 3.1 升版与 Tag 发布

1. 将版本号从 `0.1.1` 统一更新至 `0.2.0`：
   - `src/Interop/AssemblyInfo.cs`（`AssemblyVersion("0.2.0.0")`）
   - `app.manifest`（`version="0.2.0.0"`）
   - `installer/PowerDesk.iss`（`#define AppVersion "0.2.0"`）
   - `src/UI/MainWindow.xaml`（`Text="按需授权  ·  v0.2.0"`）
   - `CHANGELOG.md`（将 `## [Unreleased]` 改为 `## v0.2.0 (YYYY-MM-DD)`）
   - `README.md`、`README.zh-CN.md`（更新下载链接与版本号）
2. 本地验证并打 Tag 触发 `release.yml`：

```powershell
.\build.ps1
.\tests\FixtureChecks.ps1
.\installer\Package.ps1 -Tag v0.2.0 -CheckOnly

git status --short
git add src/Interop/AssemblyInfo.cs app.manifest installer/PowerDesk.iss src/UI/MainWindow.xaml CHANGELOG.md README.md README.zh-CN.md
git commit -m "Release PowerDesk v0.2.0"
git tag -a v0.2.0 -m "PowerDesk v0.2.0"
git push origin main
git push origin v0.2.0
```

3. 下载 CI 产出的 `PowerDesk.exe`、`PowerDesk-Setup-0.2.0.exe` 与 `SHA256SUMS.txt`，核对哈希后再发布 GitHub Release：

```powershell
# 核对本地 / 下载的发布产物与 SHA256SUMS.txt
Get-Content .\SHA256SUMS.txt
Get-FileHash -Algorithm SHA256 .\PowerDesk.exe, .\PowerDesk-Setup-0.2.0.exe |
    ForEach-Object { "{0}  {1}" -f $_.Hash.ToLowerInvariant(), (Split-Path -Leaf $_.Path) }
```

### 3.2 Winget 社区源（`zqs534.PowerDesk`）提交模板

1. 待 `https://github.com/zqs534/PowerDesk/releases/download/v0.2.0/PowerDesk-Setup-0.2.0.exe` 公开可访问后，使用 [WinGetCreate](https://learn.microsoft.com/en-us/windows/package-manager/package/wingetcreate) 生成初始清单（生成阶段**先不要自动提交**）：

```powershell
wingetcreate new https://github.com/zqs534/PowerDesk/releases/download/v0.2.0/PowerDesk-Setup-0.2.0.exe `
    --id zqs534.PowerDesk `
    --version 0.2.0 `
    --out .\winget-manifests
```

2. 人工核对生成的 YAML 清单关键字段（以实际安装包和卸载记录为准，不要从 AnyCPU 猜测架构）：
   - `PackageIdentifier: zqs534.PowerDesk`
   - `PackageVersion: 0.2.0`
   - `License: MIT`
   - `InstallerType: inno`
   - `Scope: machine`（对应 `PrivilegesRequired=admin`、`{autopf}\PowerDesk`）
   - `InstallerSha256:` 必须与 `SHA256SUMS.txt` 中 `PowerDesk-Setup-0.2.0.exe` 的 SHA-256 完全一致（大写或标准 64 位十六进制）
   - `Installers[0].InstallerSwitches.Silent: /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-`
3. 校验并在可丢弃测试机验证静默安装与卸载：

```powershell
$manifestDir = '.\winget-manifests\manifests\z\zqs534\PowerDesk\0.2.0'
winget validate --manifest $manifestDir
winget install --manifest $manifestDir --silent --accept-package-agreements --accept-source-agreements
winget uninstall --id zqs534.PowerDesk --exact --silent
```

4. 确认通过且获得提交授权后，按[微软提交流程](https://learn.microsoft.com/en-us/windows/package-manager/package/repository)向 `microsoft/winget-pkgs` 提交 PR；通过自动验证和审核后再执行 `winget show --id zqs534.PowerDesk --exact` 核实可用。正式上架前不要在 README 中宣称已支持 `winget install`。
