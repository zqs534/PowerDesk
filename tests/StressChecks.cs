using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using PowerDesk.Core;
using PowerDesk.Elevation;
using PowerDesk.Interop;
using PowerDesk.Parsers;
using PowerDesk.Safety;

namespace PowerDesk.Tests
{
    internal static partial class Program
    {
        private static void CheckStress()
        {
            Check("M6: interrupted recovery must not switch between verification and writing during consent", delegate
            {
                foreach (bool device in new[] { true, false })
                foreach (bool changed in new[] { true, false })
                {
                    var p = new FakePower(device) { Ignore = !changed, LoseAck = true };
                    Require(p.Apply().Error == ErrorCode.RecoveryRequired, "not pending");
                    p.Ignore = p.LoseAck = false;
                    var pending = p.Store.List().Single();
                    uint drift = changed ? p.Diff.Before : p.Diff.After;
                    var manager = new SnapshotManager(p.Store, p, (record, name, rollback) =>
                    {
                        p.Current = drift;
                        return true;
                    });
                    Require(manager.Rollback(pending).Error == ErrorCode.Conflict && p.Current == drift &&
                        p.Writes == 1 && p.Store.List().Single().Interrupted, "consent drift accepted");
                }
            });
            Check("M6: repeated interruptions before an apply receipt need no writes or activation", delegate
            {
                var p = new FakePower(false) { ActivationFailure = true };
                p.Store.BeforeIntentWrite = delegate { throw new IOException(); };
                Require(p.Apply().Error == ErrorCode.RecoveryRequired && p.Writes == 0, "first interruption");
                p.Store.BeforeIntentWrite = null;
                var pending = p.Store.Save(p.Store.List().Single().At(SnapshotState.RollingBack));
                p.Store.PersistIntent(pending, true);
                Require(Value(p.Open().Rollback(pending)).State == SnapshotState.RolledBack &&
                    p.Writes == 0 && p.Current == p.Diff.Before, "verification stranded");
            });
            Check("M6: interrupted rollback requires activation before success without repeating an index write", delegate
            {
                var p = new FakePower(false);
                var applied = Value(p.Apply());
                p.ActivationFailure = true;
                Require(p.Open().Rollback(applied).Error == ErrorCode.RecoveryRequired &&
                    p.Current == 100 && p.Effective == 80 && p.Writes == 2, "activation failure");
                var interrupted = p.Store.List().Single();
                Require(p.Open().Rollback(interrupted).Error == ErrorCode.RecoveryRequired &&
                    p.Current == 100 && p.Effective == 80 && p.Writes == 2, "persisted index is not activation");
                p.ActivationFailure = false;
                Require(Value(p.Open().Rollback(interrupted)).State == SnapshotState.RolledBack &&
                    p.Effective == 100 && p.Writes == 2, "repair activation only");
            });
            Check("M6: identical target values cannot skip newer changes on the same plan index", delegate
            {
                var p = new FakePower(false);
                var first = Value(p.Apply());
                Require(SpinWait.SpinUntil(() => DateTime.UtcNow > first.Created, 1000), "clock stalled");
                p.Diff = new PowerDiff(Original, Preset.All[1], p.Current, null);
                var second = Value(p.Apply());
                Require(SpinWait.SpinUntil(() => DateTime.UtcNow > second.Created, 1000), "clock stalled");
                p.Diff = first.Diff;
                var third = Value(p.Apply());
                Require(p.Open().Rollback(first).Error == ErrorCode.Conflict && p.Writes == 3 && p.Current == 80, "out of order");
                foreach (ChangeRecord change in new[] { third, second, first })
                    Require(Value(p.Open().Rollback(change)).State == SnapshotState.RolledBack &&
                        p.Current == change.Diff.Before, "rollback order");
                Require(p.Store.List().All(r => r.State == SnapshotState.RolledBack) && p.Current == 100 && p.Writes == 6, "chain");
            });
            Check("M6: mapped response restricted to caller, built-in Administrators and SYSTEM", delegate
            {
                bool verified = false;
                var reply = ElevationBroker.Simulate(ElevationAction.Requests, (nonce, action) =>
                {
                    using (var caller = WindowsIdentity.GetCurrent())
                    using (var map = MemoryMappedFile.OpenExisting(@"Local\PowerDesk-" + nonce.ToString("N"),
                        MemoryMappedFileRights.ReadWrite | MemoryMappedFileRights.ReadPermissions))
                    {
                        var security = map.GetAccessControl();
                        var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<AccessRule<MemoryMappedFileRights>>().ToArray();
                        SecurityIdentifier[] required = { caller.User, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) };
                        verified = rules.Length == required.Length && required.All(sid => rules.Any(rule =>
                            rule.IdentityReference.Equals(sid) && rule.AccessControlType == AccessControlType.Allow &&
                            rule.Rights == (MemoryMappedFileRights.ReadWrite | MemoryMappedFileRights.ReadPermissions)));
                    }
                    return ElevationBroker.SimulateReply(nonce, action, new ReportChannel { Requests = new PowerRequest[0] }, false);
                });
                Require(reply.Success && verified, "ambient mapping ACL");
            });
            Check("M6: a clock reversal cannot place a new write underneath an outstanding change", delegate
            {
                var p = new FakePower(false);
                Guid id = Guid.NewGuid();
                File.WriteAllText(p.Store.Backup(id), "fixture");
                var future = new ChangeRecord(id, DateTime.UtcNow.AddDays(1), p.Diff, p.Store.Hash(id), SnapshotState.Created);
                p.Store.Save(future);
                p.Store.Save(future.At(SnapshotState.Locked));
                p.Store.PersistIntent(p.Store.Save(future.At(SnapshotState.Executing)), false);
                p.Store.Save(future.At(SnapshotState.Applied));
                p.Current = 80;
                p.Diff = new PowerDiff(Original, Preset.All[1], p.Current, null);
                Require(!p.Apply().Success && p.Store.List().Length == 1 && p.Current == 80 && p.Confirms == 0 &&
                    p.Writes == 0, "earlier timestamp created a new record");
                Require(Value(p.Open().Rollback(future.At(SnapshotState.Applied))).State == SnapshotState.RolledBack &&
                    p.Current == 100, "clock blocked recovery");
            });
            Check("M6: a replacement pack cannot inherit the former battery health or cycle count", delegate
            {
                BatteryReport old = Value(Fixture("single"));
                old.Batteries.Single().CycleCount = 233;
                var pack = new BatteryInfo { Name = "Replacement", PowerMW = -700 };
                BatteryInfo shown = BatteryInfo.Combine(true, new[] { pack }, old).Single();
                Require(!shown.CycleCount.HasValue && !shown.HealthPercent.HasValue && shown.PowerMW == -700,
                    "swapped battery");
                pack.Name = "solo";
                Require(BatteryInfo.Combine(true, new[] { pack }, old).Single().CycleCount == 233, "lost same pack");
                var raw = new WmiBatteryProbe.Row { { "InstanceName", "P" }, { "DeviceName", "Replacement" },
                    { "Capabilities", 0x80000000u } };
                var fallback = new WmiBatteryProbe.Row { { "Name", "Former" }, { "DesignCapacity", 70000 },
                    { "FullChargeCapacity", 38000 }, { "EstimatedChargeRemaining", 91 } };
                var live = WmiBatteryProbe.Assemble(new[] { raw }, new[] { fallback }).Single();
                Require(!live.HealthPercent.HasValue && !live.Percent.HasValue, "unrelated fallback");
            });
            Check("M6: a relative pack without identification cannot make physical history measurements", delegate
            {
                const string sample = "<BatteryReport><Batteries><Battery RelativeCapacity='true'/></Batteries>" +
                    "<History><HistoryEntry StartDate='2026-01-01' FullChargeCapacity='98' ActiveDcTime='PT1H' ActiveDcEnergy='21'/></History>" +
                    "</BatteryReport>";
                var result = Value(Parser.Parse(new StringReader(sample)));
                Require(result.Batteries.Single().RelativeCapacity && !result.History.Any() &&
                    result.Usage.Single().ActiveOnBattery == TimeSpan.FromHours(1) && result.Usage[0].DischargeMWh == null,
                    "relative energy shown as mWh");
            });
            Check("M6: a compact report cannot flood the battery selector with unbounded devices", delegate
            {
                string xml = "<BatteryReport><Batteries>" +
                    string.Concat(Enumerable.Repeat("<Battery Id='Repeated'/>", 8192)) + "</Batteries></BatteryReport>";
                using (var reader = new StringReader(xml))
                {
                    Require(!Parser.Parse(reader).Success, "unbounded battery rows");
                    reader.Peek();
                }
            });
            Check("M6: a mismatched diagnostic extension preserves the destination and leaves no temporary file", delegate
            {
                string directory = Folder();
                string destination = Path.Combine(directory, "original.xml");
                File.WriteAllText(destination, "unchanged");
                bool refused = false;
                try { new Diagnostics().Export(destination, true); }
                catch (InvalidDataException) { refused = true; }
                Require(refused && File.ReadAllText(destination) == "unchanged" &&
                    Directory.GetFiles(directory).Length == 1, "unexpected overwrite");
            });
            Check("M6: report channel rejects unrecognized actions, classes and impossible duration or energy", delegate
            {
                var reply = new ReportChannel { Completed = Guid.NewGuid(),
                    Requests = new[] { new PowerRequest { Kind = RequestKind.Unknown, Owner = "Unknown" } } };
                foreach (ElevationAction a in new[] { (ElevationAction)255, ElevationAction.ProbeAdmin, ElevationAction.Requests })
                {
                    bool denied = false;
                    try { ReportChannel.Decode(a, reply.Encode(a)); } catch (InvalidDataException) { denied = true; }
                    Require(denied, "invalid typed action");
                }
                DateTimeOffset now = DateTimeOffset.UtcNow;
                foreach (var data in new[] { new SleepSession { Start = now, End = now.AddHours(1), Duration = TimeSpan.Zero },
                    new SleepSession { EnergyChangeMWh = long.MaxValue } })
                {
                    bool denied = false;
                    reply.Sessions = new[] { data };
                    try { ReportChannel.Decode(ElevationAction.SleepStudy, reply.Encode(ElevationAction.SleepStudy)); }
                    catch (InvalidDataException) { denied = true; }
                    Require(denied, "invalid metric");
                }
            });
            Check("M6: oversized reply labels are refused before accepting untrusted text", delegate
            {
                byte[] payload;
                using (MemoryStream bytes = new MemoryStream())
                using (BinaryWriter w = new BinaryWriter(bytes))
                {
                    w.Write(1); w.Write((byte)RequestKind.System); w.Write((byte)RequestOwner.Driver);
                    w.Write(new string('A', 8192));
                    payload = bytes.ToArray();
                }
                bool denied = false;
                try { ReportChannel.Decode(ElevationAction.Requests, payload); }
                catch (InvalidDataException) { denied = true; }
                Require(denied, "oversized label accepted");
            });
            Check("M6: a consumed shared request cannot be answered again", delegate
            {
                bool replayed = false;
                var answer = ElevationBroker.Simulate(ElevationAction.Requests, (nonce, action) =>
                {
                    var reply = new ReportChannel { Requests = new PowerRequest[0] };
                    int result = ElevationBroker.SimulateReply(nonce, action, reply, false);
                    replayed = ElevationBroker.SimulateReply(nonce, action, reply, false) == 0;
                    return result;
                });
                Require(!replayed && answer.Success && answer.Value.Requests.Length == 0, "more than one response");
            });
            Check("M6: Windows state segments and local timestamps exclude user-absence summary rows", delegate
            {
                var segment = Study("segments").Single();
                Require(segment.Duration == TimeSpan.FromHours(2) && segment.Start.Value.Offset == TimeSpan.FromHours(8) &&
                    segment.Type == "Sleep" && segment.EnergyChangeMWh == -800 && segment.EnergyChangePercent == -1.25 &&
                    segment.DripsPercent == 90 && segment.Offenders.Single().ActivePercent == 5, "wrong segment");
            });
            Check("M6: battery changes, unknown charge and sub-millisecond intervals do not fabricate drain", delegate
            {
                var data = Value(new SleepStudyParser().Parse(new StringReader("<SleepStudy>" +
                    "<Session BatteryCountChanged='1' EnergyChangeMWh='-2000' EnergyChangePercent='-20' Duration='PT2H'/>" +
                    "<Session EntryRemainingCapacity='-1' ExitRemainingCapacity='400' EntryFullCapacity='900'/>" +
                    "<Session DurationInUs='800' DripsResidencyInUs='400'/></SleepStudy>")));
                Require(data.Count == 3 && data.All(s => !s.HighDrain && s.EnergyChangePercent == null && s.EnergyChangeMWh == null) &&
                    data[2].Duration == TimeSpan.FromTicks(8000) && data[2].DripsPercent == 50, "fabricated metric");
            });
            Check("M6: nested summaries and foreign namespaces never create extra sessions", delegate
            {
                string text = "<SleepStudy xmlns:f='urn:external'><Session Type='Sleep' Duration='PT1H'>" +
                    "<Metadata><Session/><f:Offender Name='Unknown'/></Metadata>" +
                    "<f:Extension><Offender Name='External'/></f:Extension></Session>" +
                    "<f:Session/><f:Extension><Sessions><Session/></Sessions></f:Extension></SleepStudy>";
                var data = Value(new SleepStudyParser().Parse(new StringReader(text)));
                Require(data.Single().Offenders.Count == 0 && data.Single().Duration == TimeSpan.FromHours(1), "foreign session");
            });
            Check("M6: receipt write interrupted before flush cannot strand plan or device recovery", delegate
            {
                foreach (bool device in new[] { false, true })
                foreach (bool rollback in new[] { true, false })
                {
                    var p = new FakePower(device);
                    var applied = rollback ? Value(p.Apply()) : null;
                    p.Store.BeforeIntentWrite = delegate { throw new IOException(); };
                    var failed = rollback ? p.Open().Rollback(applied) : p.Apply();
                    Require(failed.Error == ErrorCode.RecoveryRequired && p.Writes == (rollback ? 1 : 0), "write after failure");
                    var restart = new FakePower(device, p.Root) { Current = p.Current, Effective = p.Effective };
                    Require(restart.Apply().Error == ErrorCode.RecoveryRequired && restart.Writes == 0, "replay or broken receipt");
                    var record = restart.Store.List().Single();
                    Require(Value(restart.Open().Rollback(record)).State == SnapshotState.RolledBack &&
                        restart.Current == p.Diff.Before && restart.Writes == (rollback ? 1 : 0), "recovery stranded");
                }
            });
            Check("M6: damaged private intent denies rollback and all new changes", delegate
            {
                var p = new FakePower(false);
                var applied = Value(p.Apply());
                string receipt = Directory.GetFiles(p.Store.Private, "*.intent").Single();
                File.AppendAllText(receipt, "tampered");
                var next = new FakePower(true, p.Root);
                Require(!p.Open().Rollback(applied).Success && !next.Apply().Success &&
                    p.Store.List().Single().State == SnapshotState.Applied && p.Writes == 1 && next.Writes == 0, "altered receipt");
            });
            Check("M6: quoted multiline SSIDs, network label continuations and unterminated quotes", delegate
            {
                Redactor clean = new Redactor("Demo", "MY-PC");
                foreach (string text in new[] { "SSID=\"Guest\r\nPrivateRoom\"\r\nPower OK", "无线网络名称：'Guest\nPrivateRoom'",
                    "Wi-Fi name : \"Guest\n   PrivateRoom", "SSID 2 : Guest\r\n    PrivateRoom\r\nPower OK",
                    "{\"SSID\":\"Guest\\\" WiFi\r\nPrivateRoom\"}\r\nPower OK" })
                {
                    string result = clean.Redact(text);
                    Require(!result.Contains("Guest") && !result.Contains("PrivateRoom") && result == clean.Redact(result) &&
                        (!text.EndsWith("Power OK", StringComparison.Ordinal) || result.Contains("Power OK")), "multiline label");
                }
            });
            Check("M6: custom profile roots, stack paths, expanded environment and escaped DOS names", delegate
            {
                Redactor clean = new Redactor("Demo", "MY-PC");
                foreach (string line in new[] { @"at Read() in E:\Profiles\PrivateRoom\app.cs:line 1",
                    @"failure at file:///D:/Home/PrivateRoom/Xaml.cs", @"D:\My Settings\PrivateRoom\source.cs",
                    @"${env:APPDATA}\PrivateRoom\Log", @"USERDOMAIN_ROAMINGPROFILE=PrivateRoom",
                    "PROFILE: C:/PRIVATE~1/PrivateRoom/", "path=\".\\PRIVATE~1\\PrivateRoom\"" })
                {
                    string result = clean.Redact(line);
                    Require(!result.Contains("PrivateRoom") && !result.Contains("PRIVATE~1") &&
                        result == clean.Redact(result), "private path");
                }
                Require(clean.Redact("CPU 85% / DC 80%\nPower OK").EndsWith("Power OK", StringComparison.Ordinal), "normal text");
            });
            Check("M6: an interrupted write survives losing its public manifest, even on a different target", delegate
            {
                var p = new FakePower(false) { LoseAck = true };
                Require(p.Apply().Error == ErrorCode.RecoveryRequired, "not interrupted");
                string manifest = Directory.GetFiles(p.Store.Private, "*.xml").Single();
                File.Move(manifest, manifest + ".lost");
                var unrelated = new FakePower(true, p.Root);
                Require(!unrelated.Apply().Success && unrelated.Writes == 0 &&
                    !Directory.EnumerateFiles(p.Store.Private, "*.xml").Any(), "missing manifest bypass");
                File.Move(manifest + ".lost", manifest);
                p.LoseAck = false;
                Require(Value(p.Open().Rollback(p.Store.List().Single())).State == SnapshotState.RolledBack, "restore original");
            });
            Check("M6: replaying a correct but earlier public state cannot hide an interrupted rollback", delegate
            {
                var p = new FakePower(false);
                var applied = Value(p.Apply());
                p.LoseAck = true;
                Require(p.Open().Rollback(applied).Error == ErrorCode.RecoveryRequired, "not interrupted");
                var interrupted = p.Store.Load(applied.Id);
                p.Store.Save(applied);
                var unrelated = new FakePower(true, p.Root);
                Require(!unrelated.Apply().Success && unrelated.Writes == 0, "old state bypass");
                p.Store.Save(interrupted);
                Require(Value(p.Open().Rollback(interrupted)).State == SnapshotState.RolledBack && p.Writes == 2, "repeat write");
            });
            Check("M6: matching XML, recalculated checksums and backup alone cannot grant rollback", delegate
            {
                var p = new FakePower(false);
                Guid id = Guid.NewGuid();
                File.WriteAllText(p.Store.Backup(id), "copy");
                ChangeRecord entry = new ChangeRecord(id, DateTime.UtcNow, p.Diff, p.Store.Hash(id), SnapshotState.Created);
                p.Store.Save(entry);
                p.Store.Save(entry.At(SnapshotState.Applied));
                p.Current = p.Diff.After;
                Require(!p.Open().Rollback(entry.At(SnapshotState.Applied)).Success && p.Writes == 0 &&
                    p.Confirms == 0 && p.Current == p.Diff.After, "missing independent receipt");
            });
            Check("M6: lock contention and a rejected administrative prompt never reach the target", delegate
            {
                var p = new FakePower(false);
                using (p.Store.Acquire())
                    Require(!p.Apply().Success && p.Writes == 0 && p.Confirms == 0, "concurrent writer");
                var applied = Value(p.Apply());
                p.Deny = true;
                Require(p.Open().Rollback(applied).Error == ErrorCode.Denied && p.Writes == 1 &&
                    p.Store.Load(applied.Id).State == SnapshotState.Applied, "denied rollback");
            });
            Check("M6: plan list checks full rows, one active mark, unique IDs and empty stderr", delegate
            {
                var active = new PowerPlan(Original, "Balanced");
                var plans = new[] { active, new PowerPlan(Other, "Custom") };
                foreach (string heading in new[] { "Power Scheme GUID: ", "电源方案 GUID: " })
                {
                    string first = heading + Original + "  (Balanced)";
                    string second = heading + Other + "  (Sample (1))";
                    string valid = first + " *\r\n" + second;
                    Require(PowerInspection.ListMatches(active, plans, new ProcessOutput(valid, "")), "reject valid list");
                    foreach (string invalid in new[] { first + "\n" + second + " *", valid + " *", valid + "\n" + second,
                        first + " *\n" + second + "\n" + heading + Guid.NewGuid() + "  (Extra)",
                        heading + Original + "  (" + Other + ") *", first + "\n" + second, valid + "\n" + heading + "invalid" })
                        Require(!PowerInspection.ListMatches(active, plans, new ProcessOutput(invalid, "")), "phantom plan");
                    Require(!PowerInspection.ListMatches(active, plans, new ProcessOutput(valid, "error")), "partial list");
                }
            });
            foreach (bool sleep in new[] { true, false })
                Check("M6: malformed " + (sleep ? "UTF-16 SleepStudy" : "UTF-8 battery") + " bytes never become valid XML", delegate
                {
                    string dir = Folder();
                    Require(!new ProcessRunner(dir).AcceptedBadEncoding(sleep) && !Directory.EnumerateFileSystemEntries(dir).Any(),
                        "replacement character accepted or scratch leaked");
                });
            Check("M6: concurrent cancellation drains children without touching the other readers", delegate
            {
                string dir = Folder();
                using (CancellationTokenSource source = new CancellationTokenSource())
                {
                    ProcessRunner[] readers = Enumerable.Range(0, 4).Select(i => new ProcessRunner(dir, source.Token)).ToArray();
                    var stopping = readers.Select(r => Task.Factory.StartNew(() => r.Run(ReadOnlyCommand.Sleep, 20000),
                        CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
                    var independent = Task.Run(() => new ProcessRunner(dir).Run(ReadOnlyCommand.Flood, 12000));
                    bool launched;
                    try { launched = SpinWait.SpinUntil(() => readers.All(r => r.ProcessId.HasValue), 10000); }
                    finally { source.Cancel(); }
                    Require(Task.WaitAll(stopping, 8000) && independent.Wait(12000) && launched &&
                        stopping.All(t => t.Result.Error == ErrorCode.Cancelled) &&
                        independent.Result.Success && independent.Result.Value.StandardError.Length == 262144 &&
                        independent.Result.Value.StandardOutput.Length == 262144 &&
                        !Directory.EnumerateFileSystemEntries(dir).Any(), "cancellation crossed tasks");
                }
            });
            PowerRequestsParser parser = new PowerRequestsParser();
            Check("M6: denial text cannot form a writable peripheral or a power request", delegate
            {
                foreach (string denial in new[] { "Access is denied.", "Access denied", "拒绝访问。", "访问被拒绝。",
                    "You do not have permission to perform this action.", "错误: 找不到设备" })
                {
                    Require(!parser.ParseDevices(new StringReader(denial)).Success &&
                        !parser.Parse(new StringReader("SYSTEM:\n" + denial)).Success, "false device or request");
                }
            });
            Check("M6: contradictory or interrupted wake counts are rejected", delegate
            {
                foreach (string text in new[] { "Wake History Count - 1", "Wake History Count - 0\nWake Source Count - 2",
                    "唤醒历史记录计数 - 0\n唤醒历史记录计数 - 1", "Wake History Count - 2\nWake Source Count - 0",
                    "Wake History Count - 0\nType: Device" })
                    Require(!parser.ParseLastWake(new StringReader(text)).Success, "false zero history");
                Require(Value(parser.ParseLastWake(new StringReader("Wake History Count - 1\nWake Source Count - 0"))).SourceCount == 0,
                    "valid source-less wake");
            });
            Check("M6: mixed empty and populated groups or duplicate headings are not valid requests", delegate
            {
                foreach (string text in new[] { "DISPLAY:\nNone.\n[PROCESS] A", "显示:\n[进程] B\n无",
                    "SYSTEM:\nNone\nSYSTEM:\nNone", "AWAYMODE:\n[DRIVER] A\nOTHER:\n[PROCESS] B", "SYSTEM:\n[PROCESS]" })
                    Require(!parser.Parse(new StringReader(text)).Success, "misclassified group");
            });
            Check("M6: the 4097th device stops parsing before a long unread tail", delegate
            {
                using (StringReader reader = new StringReader(string.Concat(Enumerable.Repeat("HID\n", 4097)) +
                    new string('x', 2048)))
                    Require(!parser.ParseDevices(reader).Success && reader.Peek() == 'x', "unbounded row materialization");
            });
            Check("M6: maximum device inventory, ambiguity and re-enumeration within the query budget", delegate
            {
                string[] names = Enumerable.Range(1, 4096).Select(i => "USB keyboard " + i).ToArray();
                DeviceInventory inventory = new DeviceInventory { Armed = names, All = names.ToArray(), Programmable = names };
                PowerInspection view = new PowerInspection { Active = new PowerPlan(Original, "Fixture"),
                    ListVerified = true, Devices = inventory };
                var sweep = Task.Run(() => view.Options(true).ToArray());
                Require(sweep.Wait(8000) && sweep.Result.Length == 4096 &&
                    sweep.Result[4095].DeviceKey == DeviceInventory.Key(names[4095]), "inventory stalls");
                inventory.All[4095] = "USB KEYBOARD 1";
                Require(!view.Options(true).Any(), "device vanished after refresh");
                inventory.Armed = inventory.Armed.Take(4095).ToArray();
                Require(view.Options(true).Count() == 4094, "case ambiguity");
            });
        }
    }
}
