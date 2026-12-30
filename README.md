# PowerDesk

**English** · [简体中文](README.zh-CN.md) · [Release checklist](docs/RELEASE_CHECKLIST.md) · [MIT](LICENSE)

Find out why your Windows laptop lost charge with the lid shut, what woke it, and which change you can safely undo.

![PowerDesk sleep timeline with battery loss, DRIPS residency, active devices and wake events](docs/images/sleep.png)

The screenshot uses synthetic sessions. In the selected two hours, the sample laptop lost 2.5% charge and spent 75% of the time in deep idle. Select a session to compare its active components with nearby Windows events. Activity alone cannot prove what caused the drain.

## Try it

**[PowerDesk v0.1.0](https://github.com/zqs534/PowerDesk/releases/tag/v0.1.0)** · [Portable EXE](https://github.com/zqs534/PowerDesk/releases/download/v0.1.0/PowerDesk.exe) · [Installer](https://github.com/zqs534/PowerDesk/releases/download/v0.1.0/PowerDesk-Setup-0.1.0.exe) · [SHA-256 checksums](https://github.com/zqs534/PowerDesk/releases/download/v0.1.0/SHA256SUMS.txt)

Use Windows 10 or 11 with .NET Framework 4.8 or later. The desktop UI is in Simplified Chinese. The command parsers support English and Chinese Windows output. PowerDesk needs no third-party runtime, background service or package restore.

Both executables are unsigned. Verify the source and compare your download with `SHA256SUMS.txt` before running it or approving elevation. The portable EXE includes the WPF layout and MIT license. To install into the administrator-protected `%ProgramFiles%\PowerDesk` directory, close PowerDesk and run the installer.

From the source folder, open a standard PowerShell session and run the following commands.

```powershell
.\build.ps1
.\dist\PowerDesk.exe
```

For a silent install, run this command from the download folder.

```powershell
.\PowerDesk-Setup-0.1.0.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-
```

See [packaging and manual checks](docs/RELEASE_CHECKLIST.md).

## Four views

| View | What to look for |
| --- | --- |
| [Battery](docs/images/shell.png) · 总览与电池 | Check live power, voltage and cycle count per pack. Compare full charge with design capacity and inspect 30 days of system-wide capacity history. |
| [Sleep](docs/images/sleep.png) · 睡眠审计 | Review sleep intervals, charge changes, active components and time in the deepest runtime idle platform state (DRIPS). Traditional S3 systems retain the System event view. |
| [Wake](docs/images/wake.png) · 防睡与唤醒 | Compare the last wake source with armed devices. Inspect display, system, away mode, execution, performance boost and legacy kernel requests. Disable wake for a uniquely identified device or restore a previous PowerDesk change. |
| [Plans](docs/images/policy.png) · 策略与快照 | Compare plugged-in and battery settings. On the active plan, preview a CPU maximum of 80% or 100%, sleep on lid close or USB selective suspend enabled. Modern Standby connectivity is read-only. |

Live battery readings refresh every five seconds. A zero cycle count or unsupported capacity unit can mean the driver did not supply a usable value. PowerDesk marks missing readings as unknown. Sleep flags are review hints. A session of at least ten minutes gets a drain flag at 1% per hour or higher. DRIPS below 80% gets a separate flag.

## What needs approval

Normal startup, battery history, plan inspection, wake devices and the event list run with your existing permissions. The sleep and wake pages request UAC only when you choose to collect [SleepStudy](https://learn.microsoft.com/en-us/windows-hardware/design/device-experiences/modern-standby-sleepstudy) or [power requests](https://learn.microsoft.com/en-us/windows-hardware/design/device-experiences/powercfg-command-line-options).

**Install vs. portable trust boundary**: The installer deploys `PowerDesk.exe` under `%ProgramFiles%\PowerDesk` (`PrivilegesRequired=admin`), where Administrator ACLs prevent standard-user processes from replacing the executable or placing a `PowerDesk.exe.config` file next to it. Portable mode remains supported from any folder, but if you approve UAC from a standard-user-writable directory, same-user processes can modify files in that folder; PowerDesk surfaces a notice in both the Dry-Run panel and the elevated confirmation dialog when running outside an administrator-protected directory.

For a change, review the [exact difference](docs/images/review.png), lock it and approve UAC. The elevated window checks the active plan, target and live original value independently. Compare the scope, old value, new value and fingerprint again. **Cancel if anything differs.** Neither an editable preview nor a result file can authorize a write.

PowerDesk backs up the active plan as `.pow`, records the original setting or wake state, journals the operation before writing and reads it back. Recovery verifies the backup hash and restores only the affected field or wake switch. The history survives uninstall under `%ProgramFiles%\PowerDesk.Snapshots.v2`.

An interrupted write blocks further changes. Open **策略与快照** and select the pending record to recover. If a rollback stopped after saving the original value, recovery may reactivate the current plan without writing that value again. If the current value matches neither the original nor the target, leave the record intact and investigate the external change.

## Share a diagnostic

Choose **导出脱敏诊断报告** on the sleep page to save Markdown or JSON. The report combines the current battery, sleep, request, wake and event data. It distinguishes unavailable data from an empty result. Names become report-local aliases. Raw XML, paths, request reasons and event messages stay out of the report. Timestamps and time zones remain, so review the file before sharing.

## Architecture

```mermaid
flowchart TD
    UI["WPF · asInvoker"] --> Read["Windows APIs · WMI · powercfg · System events"]
    Read --> Models["Typed results and bounded TextReader parsers"]
    Models --> UI
    Models --> Privacy["Redactor"] --> File["Markdown or JSON"]
    UI --> Review["Dry-Run and lock"] --> Broker["ElevationBroker · UAC"]
    UI -->|SleepStudy or requests| Broker
    Broker -->|Read only| Models
    Broker -->|Live checks and second approval| Snap["SnapshotManager"]
    Snap --> Store["Protected history and .pow backup"]
    Snap --> Target["One setting or device · read back · rollback"]
```

## Verify the build

```powershell
.\tests\FixtureChecks.ps1
```

The script uses the system .NET Framework C# 5 compiler with warnings as errors. It runs simulated changes, parser fixtures and offscreen WPF checks without UAC. The self-test executable excludes the real writer. Use `.\dist\PowerDesk.SelfTest.exe --inspect` and `--probe` separately for read-only hardware checks.

Local and [hosted Windows checks](https://github.com/zqs534/PowerDesk/actions/workflows/ci.yml) passed **137/137** tests. The local build of `PowerDesk.exe` is **203,264 bytes**. Four views and the confirmation panel were rendered at two sizes and 100%, 125% and 150% DPI. Live UAC, real changes, rollback and installer behavior still need manual verification.

[Changelog](CHANGELOG.md) · [Engineering constraints](AGENTS.md) · [Release and WinGet checklist](docs/RELEASE_CHECKLIST.md)
