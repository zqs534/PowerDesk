# Security Policy / 安全政策

## Reporting a Vulnerability / 漏洞汇报方式

Please **do not** open a public GitHub issue for suspected security vulnerabilities.

Report them privately through [GitHub Security Advisories](https://github.com/zqs534/PowerDesk/security/advisories/new). Include affected version, Windows build, installation mode (Installer vs. Portable), reproduction steps, and redact any personal paths, usernames, hostnames, Wi-Fi SSIDs, or raw diagnostic reports.

请**勿**在公开 Issue 中披露疑似安全漏洞，请通过 [GitHub Security Advisories](https://github.com/zqs534/PowerDesk/security/advisories/new) 私密提交。汇报时请注明受影响版本、Windows 版本、安装方式（安装版 / 便携版）及复现步骤，并先对诊断信息脱敏。

## Supported Versions / 受支持版本

Security fixes target the latest published release on `main`.

| Version | Supported |
| --- | --- |
| `0.2.x` (latest release) | Yes |
| `< 0.2.0` | No |

## Core Security Boundaries / 核心安全边界

- **Default `asInvoker` & on-demand UAC**: The executable manifest stays `asInvoker` with `uiAccess=false`. Only `ElevationBroker` invokes `runas`, accepting a strict enum allowlist, fixed flags, and a canonical one-time nonce — never arbitrary commands, file paths, scripts, or user text.
- **Installer vs. Portable trust boundary**: The installer (`PrivilegesRequired=admin`) deploys to `%ProgramFiles%\PowerDesk`, protected by Administrator ACLs so same-account standard-user processes cannot replace `PowerDesk.exe` or drop `PowerDesk.exe.config` beside it. Portable mode remains supported from any folder, but approving UAC from a standard-user-writable directory carries same-user file-tampering risk; PowerDesk surfaces explicit warnings in both the Dry-Run panel and the elevated confirmation dialog.
- **Protected snapshots & verified rollback**: All system changes flow through `SnapshotManager` (`Created → Locked → Executing → Applied → RollingBack → RolledBack`). The elevated window independently re-verifies the active plan, target, live original value, and fingerprint before writing. Backups (`.pow`) and authoritative manifests live under `%ProgramFiles%\PowerDesk.Snapshots.v2\Private`. Every write is journaled first and read back; interrupted or drifted states allow recovery only, never replay.
- **Redacted diagnostics**: `Redactor` masks usernames, hostnames, user paths, NT device paths, 8.3 short names, and Wi-Fi SSIDs, and excludes raw XML/HTML reports, request reasons, and event messages from **Copy Summary** / **Export Report**.
- **Unsigned binaries & verification**: Current release executables (`PowerDesk.exe` and `PowerDesk-Setup-<version>.exe`) are **not** code-signed. Before running or approving elevation, verify the download against `SHA256SUMS.txt` or build locally from source with `.\build.ps1` (system .NET Framework 4.x `csc.exe`, `/langversion:5`, `/noconfig`, `/nostdlib+`, `/warnaserror+`):

```powershell
Get-Content .\SHA256SUMS.txt
Get-FileHash -Algorithm SHA256 .\PowerDesk.exe, .\PowerDesk-Setup-0.2.0.exe |
    ForEach-Object { "{0}  {1}" -f $_.Hash.ToLowerInvariant(), (Split-Path -Leaf $_.Path) }
```
