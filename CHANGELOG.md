# Changelog

## v0.1.0 (unreleased)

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

### Validation still required

- Check UAC prompts, driver behavior, live writes, rollback and installer upgrades on a disposable Windows test machine before release. See the [release checklist](docs/RELEASE_CHECKLIST.md).
