# PowerDesk

[![Windows CI](https://github.com/zqs534/PowerDesk/actions/workflows/ci.yml/badge.svg)](https://github.com/zqs534/PowerDesk/actions/workflows/ci.yml)
[![Latest Release](https://img.shields.io/github/v/release/zqs534/PowerDesk?display_name=tag&color=08786D)](https://github.com/zqs534/PowerDesk/releases/latest)
[![License: MIT](https://img.shields.io/badge/License-MIT-08786D)](LICENSE)
[![Windows 10 / 11 (.NET 4.8+)](https://img.shields.io/badge/Windows-10%20%2F%2011%20(.NET%204.8%2B)-142C3B)](#try-it)

**English** · [简体中文](README.zh-CN.md) · [Security](SECURITY.md) · [Privacy](PRIVACY.md) · [Release checklist](docs/RELEASE_CHECKLIST.md) · [MIT](LICENSE)

Find out why your Windows laptop lost charge with the lid shut, what woke it, and which change you can safely undo.

- **~256 KB, zero dependencies**: pure .NET Framework 4.x / WPF executable with no NuGet packages, background service or runtime installer.
- **Instant bilingual UI (`中文 / EN`)**: auto-matches your Windows display language on first launch (Chinese → `zh-CN`, others → `en-US`) with a one-click top-bar toggle and fail-safe preference persistence.
- **On-demand UAC & verified rollback**: runs as `asInvoker`, backs up the active power plan as `.pow`, re-confirms exact fingerprints inside the elevated window, and rolls back only the affected setting or device.

![PowerDesk sleep timeline (English UI) with battery loss, DRIPS residency, active devices and wake events](docs/images/en/sleep.png)

*Synthetic fixture data shown above. In the selected two-hour session, charge dropped 2.5% with 75% DRIPS residency. Activity clues help you investigate and do not prove causality on their own.*

## Try it

**[PowerDesk v0.2.1](https://github.com/zqs534/PowerDesk/releases/tag/v0.2.1)** · [Portable EXE](https://github.com/zqs534/PowerDesk/releases/download/v0.2.1/PowerDesk.exe) · [Installer](https://github.com/zqs534/PowerDesk/releases/download/v0.2.1/PowerDesk-Setup-0.2.1.exe) · [SHA-256 checksums](https://github.com/zqs534/PowerDesk/releases/download/v0.2.1/SHA256SUMS.txt)

Use Windows 10 or 11 with .NET Framework 4.8 or later. The desktop UI supports **English** and **Simplified Chinese** (click **`中文 / EN`** in the top bar at any time); command parsers recognize both English and Chinese Windows output.

Both executables are unsigned. Verify the source and compare your download with `SHA256SUMS.txt` before running it or approving elevation. The portable EXE embeds the WPF layout and MIT license. To install into the administrator-protected `%ProgramFiles%\PowerDesk` directory, close PowerDesk and run the installer.

From the source folder, open a standard PowerShell session and run:

```powershell
.\build.ps1
.\dist\PowerDesk.exe
```

For a silent install, run from the download folder:

```powershell
.\PowerDesk-Setup-0.2.1.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-
```

See [packaging and manual checks](docs/RELEASE_CHECKLIST.md).

## Four views

| View | Preview | What to look for |
| --- | --- | --- |
| **Battery** · 总览与电池 | ![Battery overview](docs/images/en/shell.png) | Check live power, voltage and cycle count per pack. Compare full charge with design capacity and inspect 30 days of system-wide capacity history. |
| **Sleep Audit** · 睡眠审计 | ![Sleep audit](docs/images/en/sleep.png) | Review sleep intervals, charge changes, active components and deepest runtime idle platform state (DRIPS). Legacy S3 systems retain the System event view. |
| **Wake & Requests** · 防睡与唤醒 | ![Wake and requests](docs/images/en/wake.png) | Compare the last wake source with armed devices. Inspect display, system, away mode, execution, performance boost and legacy kernel requests. Disable or restore wake for uniquely identified devices. |
| **Plans & History** · 策略与快照 | ![Plans and history](docs/images/en/policy.png) | Compare plugged-in and battery settings. On the active plan, preview CPU max 80%/100%, lid close sleep or USB selective suspend enabled. Modern Standby connectivity is read-only. |

Live battery readings refresh every five seconds. A zero cycle count or unsupported capacity unit can mean the driver did not supply a usable value; PowerDesk marks missing readings as unknown. Sleep flags are screening hints: a session of at least 10 minutes gets a drain flag at ≥1%/hr, and DRIPS below 80% gets a separate flag.

## What needs approval

Normal startup, battery history, plan inspection, wake devices and the event list run with your existing permissions. The sleep and wake pages request UAC only when you choose to collect [SleepStudy](https://learn.microsoft.com/en-us/windows-hardware/design/device-experiences/modern-standby-sleepstudy) or [power requests](https://learn.microsoft.com/en-us/windows-hardware/design/device-experiences/powercfg-command-line-options).

**Install vs. portable trust boundary**: The installer deploys `PowerDesk.exe` under `%ProgramFiles%\PowerDesk` (`PrivilegesRequired=admin`), where Administrator ACLs prevent standard-user processes from replacing the executable or placing a `PowerDesk.exe.config` file next to it. Portable mode remains supported from any folder, but if you approve UAC from a standard-user-writable directory, same-user processes can modify files in that folder; PowerDesk surfaces a notice in both the Dry-Run panel and the elevated confirmation dialog when running outside an administrator-protected directory.

For a change, review the exact difference below, lock it and approve UAC. The elevated window checks the active plan, target and live original value independently. Compare the scope, old value, new value and fingerprint again. **Cancel if anything differs.** Neither an editable preview nor a result file can authorize a write.

![Dry-Run confirmation diff preview](docs/images/en/review.png)

PowerDesk backs up the active plan as `.pow`, records the original setting or wake state, journals the operation before writing and reads it back. Recovery verifies the backup hash and restores only the affected field or wake switch. History survives uninstall under `%ProgramFiles%\PowerDesk.Snapshots.v2`.

An interrupted write blocks further changes. Open **Plans & History** and select the pending record to recover. If a rollback stopped after saving the original value, recovery may reactivate the current plan without writing that value again. If the current value matches neither the original nor the target, leave the record intact and investigate the external change.

## Share a diagnostic

Choose **Copy Summary** to put a redacted Markdown snapshot on your clipboard (ideal for GitHub Issues or forums), or **Export Report** on the sleep page to save Markdown or JSON. The report combines current battery, sleep, request, wake and event data, distinguishing unavailable data from empty results. Names become report-local aliases. Raw XML, paths, request reasons and event messages stay out of the report. Timestamps and time zones remain, so review the file before sharing.

## Architecture

```mermaid
flowchart TD
    UI["WPF · asInvoker · zh-CN / en-US"] --> Read["Windows APIs · WMI · powercfg · System events"]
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

The script compiles with the system .NET Framework C# 5 compiler (`/warnaserror+`) and runs simulated changes, parser fixtures, localization parity checks and offscreen bilingual WPF checks without UAC. The self-test executable excludes the real writer. Use `.\dist\PowerDesk.SelfTest.exe --inspect` and `--probe` separately for read-only hardware checks.

Latest local verification on this branch passed **154/154** checks (`7` build/packaging/workflow/README/smoke-guard/release-notes + `127` headless self-tests + `20` offscreen bilingual WPF & concurrency checks at 100%, 125% and 150% DPI). See [hosted Windows CI](https://github.com/zqs534/PowerDesk/actions/workflows/ci.yml) for the latest runner status. Live UAC collection, reversible power policy modification with `.pow` backup and one-click rollback, and administrator installer install/uninstall (preserving recovery data) have passed local Windows manual acceptance. Both executables remain unsigned; verify `SHA256SUMS.txt` before running or approving elevation.

[Changelog](CHANGELOG.md) · [Engineering constraints](AGENTS.md) · [Release and WinGet checklist](docs/RELEASE_CHECKLIST.md)
