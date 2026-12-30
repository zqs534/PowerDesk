using System;
using System.IO;
using System.Linq;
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
        private static void CheckAuditOne()
        {
            Check("M2: truncated UTF-8 and UTF-16 BOM, GBK and overflowing stderr are rejected", delegate
            {
                string dir = Folder();
                ProcessRunner runner = new ProcessRunner(dir);
                foreach (ReadOnlyCommand c in new[] { ReadOnlyCommand.InvalidUtf8Bom, ReadOnlyCommand.InvalidUtf16Bom,
                    ReadOnlyCommand.InvalidGbk })
                    Require(!runner.Run(c, 8000, 936).Success, "replacement data accepted");
                Require(runner.Run(ReadOnlyCommand.OverflowError, 8000).Error == ErrorCode.OutputLimit &&
                    Directory.GetFileSystemEntries(dir).Length == 0, "stderr or scratch");
            });
            Check("M2: device query never silently canonicalizes padded or malformed names", delegate
            {
                foreach (string name in new[] { " Keyboard", "Keyboard ", "Driver\uFFFD", "USB\tDevice", "A\u202EB" })
                {
                    var rows = new PowerRequestsParser().ParseDevices(new StringReader(name));
                    Require(!rows.Success || (rows.Value.Single() == name && !DeviceInventory.SafeName(name)), "unsafe name");
                }
            });
            Check("M2: tampered backup of an outstanding change blocks unrelated new writes", delegate
            {
                FakePower p = new FakePower(false);
                ChangeRecord item = Value(p.Apply());
                File.AppendAllText(p.Store.Backup(item.Id), "broken");
                FakePower second = new FakePower(true, p.Root);
                SnapshotManager manager = new SnapshotManager(p.Store, second, (r, n, b) => true);
                Require(manager.Run(Guid.NewGuid(), second.Diff.Fingerprint, true, false).Error == ErrorCode.Integrity &&
                    p.Store.List().Length == 1 && second.Writes == 0, "damaged backup bypass");
            });
            Check("M2: fresh preview cannot mask third value on an applied index", delegate
            {
                FakePower p = new FakePower(false);
                Value(p.Apply());
                p.Current = 61;
                p.Diff = new PowerDiff(Original, Preset.All[0], 61, null);
                Require(p.Apply().Error == ErrorCode.Conflict && p.Current == 61 && p.Writes == 1 &&
                    p.Store.List().Length == 1, "drift treated as new baseline");
            });
            Check("M2: impossible DRIPS or inverted session in typed report must not be displayed", delegate
            {
                foreach (SleepSession s in new[] { new SleepSession { DripsPercent = -1 },
                    new SleepSession { Start = DateTimeOffset.UtcNow, End = DateTimeOffset.UtcNow.AddHours(-1) } })
                {
                    bool denied = false;
                    var reply = new ReportChannel { Sessions = new[] { s } };
                    try { ReportChannel.Decode(ElevationAction.SleepStudy, reply.Encode(ElevationAction.SleepStudy)); }
                    catch (InvalidDataException) { denied = true; }
                    Require(denied, "invalid typed reply");
                }
            });
        }

        private static void CheckAuditTwo()
        {
            Check("M2: closing a reader cancels its process and prevents a second launch", delegate
            {
                string dir = Folder();
                using (CancellationTokenSource source = new CancellationTokenSource())
                {
                    var runner = new ProcessRunner(dir, source.Token);
                    Task<OperationResult<ProcessOutput>> pending = Task.Run(() => runner.Run(ReadOnlyCommand.Sleep, 15000));
                    try
                    {
                        Require(SpinWait.SpinUntil(() => runner.ProcessId.HasValue, 5000), "process not started");
                    }
                    finally { source.Cancel(); }
                    Require(pending.Wait(5000) && pending.Result.Error == ErrorCode.Cancelled &&
                        runner.Run(ReadOnlyCommand.EchoEnglish, 1000).Error == ErrorCode.Cancelled &&
                        !runner.ProcessId.HasValue && Directory.GetFileSystemEntries(dir).Length == 0, "cancel failed");
                }
            });
            Check("M2: stack trace, environment variables, UNC paths and multiline network labels", delegate
            {
                Redactor filter = new Redactor("TestPerson", "TEST-HOST");
                string[] inputs = {
                    @"at Main in \\OtherHost\Profiles\Guest\private.cs:line 1",
                    @"%USERPROFILE%\Desktop\private.txt",
                    @"$env:LOCALAPPDATA\Vendor\private.log",
                    @"USERPROFILE=D:\Custom\Guest\private",
                    @"USERNAME=private", @"COMPUTERNAME=private",
                    "SSID :\r\n  \r\n private\nPower OK",
                    "<w:SSID xmlns:w='urn:x'>\n<w:name>private</w:name>\n</w:SSID>",
                    @"failure in C:\DOCUME~1\GUEST~1\private.txt"
                };
                foreach (string input in inputs)
                {
                    string masked = filter.Redact(input);
                    Require(!masked.Contains("private") && !masked.Contains("Guest") && !masked.Contains("OtherHost") &&
                        masked == filter.Redact(masked), "leaked identifier");
                }
            });
            Check("M2: partial WMI on a two-pack system keeps the uniquely identified other pack", delegate
            {
                BatteryReport full = Value(Fixture("multiple"));
                var combined = BatteryInfo.Combine(true, new[] { new BatteryInfo { Name = "Display", PowerMW = 700 } }, full);
                Require(combined.Length == 2 && combined[0].PowerMW == 700 && combined[1].Name == "Base" &&
                    combined[1].CycleCount == 267, "missing second pack");
                Require(BatteryInfo.Combine(true, new[] { new BatteryInfo { Name = "Other" } }, full).Length == 1,
                    "ambiguous double count");
            });
            Check("M2: WMI sentinel capacities, overflows and dormant zero values stay distinct", delegate
            {
                var rows = new[] { new WmiBatteryProbe.Row { { "InstanceName", "A" }, { "Capabilities", 0x80000000u },
                    { "FullChargedCapacity", uint.MaxValue }, { "DesignedCapacity", 0 }, { "ChargeRate", ulong.MaxValue },
                    { "Charging", true }, { "Voltage", 0 }, { "CycleCount", int.MaxValue } } };
                var pack = WmiBatteryProbe.Assemble(rows, new WmiBatteryProbe.Row[0]).Single();
                Require(!pack.HealthPercent.HasValue && !pack.CycleCount.HasValue && !pack.VoltageMV.HasValue &&
                    !pack.PowerMW.HasValue && !pack.FullChargeCapacityMWh.HasValue, "invalid WMI");
            });
            Check("M2: reject deep XML before materializing the tree in either parser", delegate
            {
                string nested = string.Concat(Enumerable.Repeat("<x>", 256)) + string.Concat(Enumerable.Repeat("</x>", 256));
                Require(!new SleepStudyParser().Parse(new StringReader("<SleepStudy><Session/>" + nested + "</SleepStudy>")).Success,
                    "unbounded sleep nesting");
                Require(!Parser.Parse(new StringReader("<BatteryReport><Batteries><Battery Id='A'/></Batteries>" +
                    nested + "</BatteryReport>")).Success, "unbounded battery nesting");
            });
            Check("M2: oversized sleep and battery XML fail closed with caller readers still open", delegate
            {
                string huge = new string('x', 16 * 1024 * 1024);
                using (StringReader s = new StringReader("<SleepStudy><Session/>" + huge + "</SleepStudy>"))
                using (StringReader b = new StringReader("<BatteryReport><Batteries><Battery Id='A'/></Batteries>" +
                    huge.Substring(0, 8 * 1024 * 1024) + "</BatteryReport>"))
                {
                    Require(!new SleepStudyParser().Parse(s).Success && !Parser.Parse(b).Success, "accepted huge report");
                    s.Peek(); b.Peek();
                }
            });
            Check("M2: oversized console line fails before reading an unbounded tail", delegate
            {
                using (StringReader s = new StringReader(new string('x', 64000)))
                    Require(!new PowerRequestsParser().ParseDevices(s).Success && s.Peek() == 'x', "read past limit");
            });
            Check("M2: unexpected SleepStudy error envelope is not an empty clean study", delegate
            {
                Require(!new SleepStudyParser().Parse(new StringReader("<SleepStudy><Error>Unavailable</Error></SleepStudy>")).Success,
                    "false success");
            });
            Check("M2: relative sleep capacities in attributes cannot be labeled as mWh", delegate
            {
                string sample = "<SleepStudy><Batteries><Battery RelativeCapacity='true'/></Batteries>" +
                    "<Session EntryRemainingCapacity='90' ExitRemainingCapacity='85' EntryFullCapacity='100'/></SleepStudy>";
                var s = Value(new SleepStudyParser().Parse(new StringReader(sample))).Single();
                Require(s.EnergyChangeMWh == null && s.EnergyChangePercent == -5, "relative units");
            });
        }
    }
}
