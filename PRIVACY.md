# Privacy Policy

This Privacy Policy describes how **PowerDesk** (`zqs534.PowerDesk`, both Installer and Portable builds) handles local data on your Windows device.

## Summary: Completely Offline, Zero Telemetry

- **No network requests**: PowerDesk runs 100% offline. It makes no outbound network connections, does not check for updates automatically, and runs no background service.
- **No telemetry or tracking**: PowerDesk does not collect, log, sell, or transmit any telemetry, analytics, crash reports, account identifiers, or personal data to the authors or any third party.
- **On-demand in-memory inspection**: Live battery metrics, SleepStudy sessions, power requests, armed wake devices, and System event entries are queried locally from Windows APIs, WMI, `powercfg`, and the Windows Event Log into memory for display only. They are not written to a persistent database unless you explicitly export a report or apply a power-setting change.

## Local Data Stored on Your Device

PowerDesk stores only the minimal local state required for safe power-setting rollback, UI language persistence, user-requested diagnostic exports, and short-lived command execution:

| Category | Local Path | Contents & Purpose | Retention & Access Control |
| --- | --- | --- | --- |
| **Power policy snapshots, `.pow` backups, change history, and rollback journals** | `%ProgramFiles%\PowerDesk.Snapshots.v2` (and `%ProgramFiles%\PowerDesk.Snapshots.v2\Private`) | Stores `.pow` backups of the active power plan, original/target values, SHA-256 verification manifests, one-time nonces, transaction locks, and rollback state so power-setting changes can be verified and undone safely. | Protected by Administrator ACLs (`Administrators` and `SYSTEM` full control; standard `Users` have read-only access to public summary records and no access to `Private`). Preserved intentionally across uninstalls so prior power changes remain safely recoverable. |
| **UI language preference** | `%LOCALAPPDATA%\PowerDesk\language.cfg` | Stores only a single plain-text language tag (`en-US` or `zh-CN`) when you switch the interface language. | Standard user file; persists until changed or deleted. |
| **User-initiated diagnostic reports** | User-selected `.md` or `.json` file path (or local clipboard via **Copy Summary**) | Redacted summary of currently loaded battery, sleep, request, wake, and event data. Created only when you explicitly click **Export Report** or **Copy Summary**. | Never sent automatically; stored only where you choose to save it. |
| **Controlled temporary files** | `%TEMP%\PowerDesk-*` | Scoped temporary scratch directories and files used while running read-only `powercfg` probes (such as battery report, SleepStudy XML, or `.pow` export staging) and Dry-Run review tickets (`DeleteOnClose`). | Automatically deleted in all exit paths (`finally` blocks and OS delete-on-close handles). |

### Automatic Redaction Before Diagnostic Export

Before any diagnostic report is written to disk or copied to the clipboard, PowerDesk's `Redactor` (`src/Safety/Redactor.cs`) and `Diagnostics` exporter (`src/Safety/Diagnostics.cs`) enforce fail-closed sanitization:

- Masks Windows usernames, hostnames, drive/user/NT device paths, UNC paths, environment-variable paths, 8.3 short filenames, and Wi-Fi SSIDs.
- Replaces device, driver, and process names with report-local aliases (`Source-1`, `Source-2`, etc.).
- Excludes raw XML/HTML `powercfg` reports, power-request reason strings, and System event message bodies.
- Timestamps and local time zones are retained to keep sleep timelines useful; please review exported files before sharing them publicly.

## Your Control and How to Delete Data

You remain in full control of all local files created by PowerDesk:

1. **Delete UI language preference**: View or delete `%LOCALAPPDATA%\PowerDesk\language.cfg` (or remove the `%LOCALAPPDATA%\PowerDesk` folder) at any time under your normal user account.
2. **Inspect or delete power snapshots and rollback history**: You may view public history records under `%ProgramFiles%\PowerDesk.Snapshots.v2`. Once you no longer need rollback recovery for past power-policy changes, delete `%ProgramFiles%\PowerDesk.Snapshots.v2` from an elevated (Administrator) File Explorer or PowerShell session:
   ```powershell
   Remove-Item -LiteralPath "$env:ProgramFiles\PowerDesk.Snapshots.v2" -Recurse -Force
   ```
   *Note: Deleting this directory permanently removes `.pow` backups and rollback journals for previously applied power changes.*
3. **Delete exported diagnostic reports**: Remove any `.md` or `.json` files from the folder where you saved them.
4. **Temporary files**: Scoped temporary files under `%TEMP%` are cleaned up automatically on exit. If an abrupt power loss ever leaves a `PowerDesk-*` folder or file in `%TEMP%`, you can delete it safely.

## Questions and Security Reporting

- For questions about this Privacy Policy or PowerDesk's local data handling, open an issue at [github.com/zqs534/PowerDesk/issues](https://github.com/zqs534/PowerDesk/issues).
- For security boundaries and private vulnerability reporting, see [SECURITY.md](SECURITY.md).
