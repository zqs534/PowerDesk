# Changelog

## v0.2.1 (2026-12-31)

[Download PowerDesk v0.2.1](https://github.com/zqs534/PowerDesk/releases/tag/v0.2.1)

### Security, reliability and release fixes

- **Public mirror reconciliation & lag handling (`BUG-10`)**: Added `ChangeStore.SyncPublicMirrors()` to reconcile `Private` authoritative records into the read-only public mirror after reader/AV locks clear, and `ElevationBroker.VerifyCompletedMirror()` to retry transient mirror lag and separate temporary lock delay (`ErrorCode.Unavailable`) from integrity failures (`ErrorCode.Integrity`).
- **`v0.1.0 → v0.2.x` legacy snapshot migration (`BUG-11`)**: Added verified one-time migration (`ChangeStore.MigrateLegacyRecords()` + `Private\.journal.v2` marker) so machines upgrading from `v0.1.0` keep full rollback and write support without weakening post-migration integrity checks.
- **Hardened release workflow & notes extraction (`BUG-12`, `BUG-13`)**: Fixed Windows PowerShell 5.1 `gh release view *> $null` abort under `$ErrorActionPreference = 'Stop'` in `release.yml`, added pre-publish SemVer & `SHA256SUMS.txt` verification, and unified `$PWD`-relative path resolution plus strict SemVer validation in `Extract-ReleaseNotes.ps1`.
- **Bilingual live-toggle, trust check & hotkey fixes (`BUG-14`, `BUG-15`, `BUG-16`)**: Dynamically re-localize active notices, Overview `Updated` timestamps, battery report errors, and Chinese Windows `SleepStudy` session/offender types; strip UTF-8 BOM from `language.cfg`; harden `ChangeStore.IsProtectedLocation` / `IsProtectedExecutable` to check fixed local drives, ancestor ACLs, and executable file ACLs; guard shortcuts while `ComboBox` dropdowns are open, require unmodified `Esc`, and preserve export progress notices across tab switches.

### Testing and limitations

- Local automated verification passed **154/154** checks (`7` build/packaging/workflow/README/smoke-guard/release-notes + `127` headless self-tests + `20` offscreen bilingual WPF checks at 100%, 125% and 150% DPI) with zero compiler warnings under `.NET Framework 4.x csc.exe /langversion:5 /noconfig /nostdlib+ /warnaserror+`.
- Both executables remain unsigned; verify the download source and compare `SHA256SUMS.txt` before running or approving elevation.

## v0.2.0 (2026-12-31)

[Download PowerDesk v0.2.0](https://github.com/zqs534/PowerDesk/releases/tag/v0.2.0)

### Added

- **Zero-dependency bilingual UI (`zh-CN` / `en-US`)**: Pure C# 5 localization layer (`src/Core/Localization.cs`) covering all 4 navigation pages, status bars, buttons, Dry-Run review, portable trust notices, elevated confirmation dialogs, empty/error states, and redacted Markdown export headings. Auto-matches `CultureInfo.CurrentUICulture` on first launch, offers a one-click top-bar `中文 / EN` toggle with live flicker-free refresh, and persists preference fail-safely under `%LOCALAPPDATA%\PowerDesk\language.cfg`.
- **Bilingual HiDPI preview screenshots & README upgrade**: Added `-ExportDocs` offscreen rendering in `tests/ShellChecks.ps1` to generate 10 clean synthetic HiDPI PNGs (`docs/images/*.png` and `docs/images/en/*.png`), refreshed `README.md` and `README.zh-CN.md`, and added README image existence & privacy checks in `tests/FixtureChecks.ps1`.
- **One-click copy redacted summary**: Added **Copy Summary** / **复制脱敏摘要** on the Sleep page using the same `Redactor`-verified Markdown export pipeline so users can paste clean diagnostics straight into forums or GitHub Issues.
- **Fact-based sleep anomaly guidance**: Added `src/Core/SleepAdvisor.cs` to surface concise, objective bilingual next-step hints on flagged sessions (high drain or `DRIPS < 80%`) based strictly on the parsed top offender category.
- **Keyboard shortcuts & full tooltips**: Added `F5` refresh, `Ctrl+1..4` page switching (guarded while authorizing), `Esc` to cancel Dry-Run review, and full tooltips on long power plan names, dropdown items, devices, and drivers.
- **Hosted-CI installer smoke test (`GAP-05`) & concurrency tests**: Added `.github/scripts/Smoke-Installer.ps1` (strictly fail-closed outside GitHub-hosted elevated Windows runners) to `.github/workflows/ci.yml` to verify silent install, payload hashes, Start Menu shortcut, Uninstall registry entry, `ChangeStore.IsProtectedLocation` ACLs, silent uninstall, and snapshot-directory preservation. Added deterministic gated-probe tests covering mid-flight async language switching, closing blocked during authorization, and cancellation/disposal cleanup.
- **Release & WinGet readiness**: Reorganized `docs/RELEASE_CHECKLIST.md` with a 5-minute manual UAC acceptance checklist and `v0.2.0` / WinGet (`zqs534.PowerDesk`) command templates.

### Testing and limitations

- Local automated verification passed **147/147** checks (`6` build/packaging/workflow/README/smoke-guard + `123` headless self-tests + `18` offscreen bilingual WPF checks at 100%, 125% and 150% DPI) with zero compiler warnings under `.NET Framework 4.x csc.exe /langversion:5 /noconfig /nostdlib+ /warnaserror+`.
- Local Windows laptop manual acceptance passed: standard-token startup and `zh-CN`/`en-US` UI switching, live UAC SleepStudy and `/requests` collection, reversible power preset change with protected `.pow` snapshot read-back and one-click rollback, and administrator installer install/uninstall preserving `%ProgramFiles%\PowerDesk.Snapshots.v2`.
- Both executables remain unsigned; verify the download source and compare `SHA256SUMS.txt` before running or approving elevation. See the [release checklist](docs/RELEASE_CHECKLIST.md).

## v0.1.1 (2026-12-30)

[Download PowerDesk v0.1.1](https://github.com/zqs534/PowerDesk/releases/tag/v0.1.1)

### Security and reliability fixes

- **Admin-protected installer and portable trust notice (BUG-01)**: Switched `installer/PowerDesk.iss` to `PrivilegesRequired=admin` and `%ProgramFiles%\PowerDesk` (`{autopf}\PowerDesk`) so standard-user processes cannot replace `PowerDesk.exe` or drop `PowerDesk.exe.config` beside it. Portable execution remains supported and now surfaces a clear trust-boundary notice in both the Dry-Run panel and elevated confirmation dialog when running outside an administrator-protected directory.
- **Authoritative snapshot journal decoupled from public mirror (BUG-02)**: Moved authoritative snapshot manifests into the administrator-only `Private` directory, treating public `.xml` files as best-effort read-only mirrors so concurrent `FileShare.Read` handles or antivirus scans can no longer interrupt elevated `Apply`/`Rollback` transactions or strand them in `RecoveryRequired`. `ChangeStore.Load` now opens files with `FileShare.ReadWrite | FileShare.Delete` and bounded retry.
- **Redactor word boundaries, Wi-Fi adapter visibility and pattern coverage (BUG-03, BUG-04, BUG-07)**: Added ASCII word boundaries to user/host identity redaction and decoupled `Diagnostics.Render` from matching schema keys/headings so short or common usernames/hostnames (`pc`, `dev`, `tim`, `desk`, `DELL`, `HP`, `id`) no longer break diagnostic exports or hardware wake management. Narrowed `Redactor.Label` so real Wi-Fi adapter names (`Intel(R) Wi-Fi 6E AX211 160MHz`, etc.) remain visible and controllable while SSIDs and network labels stay masked. Added redaction coverage for `\Device\...` NT paths, punctuated 8.3 short names and self-closing `<SSID .../>` elements.
- **SleepStudy, power requests and device query hardening (BUG-05, BUG-06)**: Aligned `SleepStudyParser` with `ReportChannel`'s 365-day cap and `DateTimeOffset` bounds, added alias-key fallback for unparseable/placeholder attributes, bounded `ReportChannel.ReadStamp` ticks and mapped decode failures to `ErrorCode.Integrity`. Hardened `PowerRequestsParser` against colon-ending and `[tag]` free-text reason lines, and prevented a single control-character device name in `all_devices` from disabling the entire wake inventory.
- **Recovery reachability, ticket lifetime, timezone and concurrency fixes (BUG-08, BUG-09, GAP-06)**: Exposed direct recovery previews on the Wake page for interrupted device snapshots still listed in `Armed`; aligned the elevation ticket lifetime with the 3-minute `WaitForExit` timeout and added 30-second backward NTP clock-skew tolerance; parsed offset-less `LocalScanTime` as local time; defended `PowerInspection.Enumerate` against duplicate plan GUIDs; added `refreshQueued` follow-up probing to eliminate transient false plan drift on manual refresh; included sanitized failure reasons in `SelfTest` logs.

### Testing and limitations

- Local automated verification passed **137/137** checks (`4` build/packaging/workflow checks + `118` headless self-tests + `15` offscreen WPF checks) with zero compiler warnings under `.NET Framework 4.x csc.exe /langversion:5 /noconfig /nostdlib+ /warnaserror+`.
- Both executables remain unsigned. Automated tests simulate writes and rollback without UAC. Live UAC, real power policy changes, real device wake changes, rollback and installer installation/upgrade/uninstall still require manual verification. See the [release checklist](docs/RELEASE_CHECKLIST.md).

## v0.1.0 (2026-12-30)

[Download PowerDesk v0.1.0](https://github.com/zqs534/PowerDesk/releases/tag/v0.1.0)

### Battery and sleep

- See charging power, voltage, cycle count and health for individual batteries, with 30 days of system-wide capacity history.
- Inspect Modern Standby sessions, energy loss, DRIPS residency and active components. Match each session with nearby System events. On systems without SleepStudy data the event list remains available.
- Check the last wake source, armed devices and six classes of power requests. The parsers recognize Chinese and English output.
- Save a Markdown or JSON diagnostic summary. The export uses aliases for names and leaves out raw reports, request details and event messages.

### Changes and recovery

- Compare AC and DC values across plans. Preview a single preset on the active plan or disable wake for a uniquely identified device.
- Confirm the exact change again in the elevated window. PowerDesk checks live values, saves a protected plan backup, journals each write and reads back the result.
- Restore the affected value or device from history. An interrupted transaction blocks new writes. Recovery stops when the live value has changed independently.
- Run the portable Windows executable or use the per-user installer. Uninstall keeps recovery data and exported reports.

### Testing and limitations

- Both executables are unsigned. Automated tests simulate writes and rollback. Live UAC, power changes, device wake changes, rollback and installation have not been manually verified. See the [release checklist](docs/RELEASE_CHECKLIST.md).
