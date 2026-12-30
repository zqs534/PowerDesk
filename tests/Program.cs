using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using PowerDesk.Core;
using PowerDesk.Elevation;
using PowerDesk.Interop;
using PowerDesk.Parsers;
using PowerDesk.Safety;

namespace PowerDesk.Tests
{
    internal static partial class Program
    {
        private static int total;
        private static int passed;
        private static string root;

        private static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--child") return Child(args[1]);
            // Exercise the file-backed transport in a second unprivileged test process.
            // The shipping application always checks the administrator token first.
            Guid nonce;
            if (args.Length == 2 && args[0] == "--fixture-reply" && Guid.TryParseExact(args[1], "N", out nonce))
                return ElevationBroker.SimulateReply(nonce, ElevationAction.SleepStudy,
                    new ReportChannel { Sessions = Study("en") }, false);
            if (ElevationBroker.TryValidate(args, out nonce) && args[1] == "probe-admin")
                return ElevationBroker.WriteProbeResult(nonce);
            if (args.Length == 1 && args[0] == "--inspect")
            {
                PowerInspection view = PowerInspection.Read(new ProcessRunner(AppDomain.CurrentDomain.BaseDirectory));
                Log("Standard={0}, lastwake={1}, armed={2}, programmable={3}, all={4}, unique targets={5}",
                    !new WindowsPowerProbe().ReadAdministrator().Value, view.Wake == null ? -1 : view.Wake.Count,
                    view.Devices.Armed == null ? -1 : view.Devices.Armed.Length,
                    view.Devices.Programmable == null ? -1 : view.Devices.Programmable.Length,
                    view.Devices.All == null ? -1 : view.Devices.All.Length, view.Options(true).Count());
                Log("Schemes={0}, list agrees={1}, active={2}, modern={3}", view.Plans == null ? -1 : view.Plans.Length,
                    view.ListVerified, view.Active == null ? "unknown" : view.Active.Id.ToString("D"), view.Modern);
                foreach (var pair in view.Values)
                    Log("{0} AC={1} DC={2}", pair.Key.Setting, pair.Value[0], pair.Value[1]);
                Log("System events={0}", view.Events == null ? -1 : view.Events.Length);
                if (view.Events != null)
                    foreach (var group in view.Events.GroupBy(e => e.Id)) Log("ID={0} count={1}", group.Key, group.Count());
                return 0;
            }
            if (args.Length == 1 && args[0] == "--probe")
            {
                MachineCapabilities m = MachineCapabilities.Detect(new WindowsPowerProbe());
                Log("Privilege={0} Device={1} Battery={2} AC={3} ModernStandby={4} Plan={5} Named={6}",
                    m.Privilege, m.MachineType, m.HasBattery, m.Battery.OnAc, m.SupportsModernStandby,
                    m.ActivePlan == null ? "Unavailable" : m.ActivePlan.Id.ToString("D"),
                    m.ActivePlan != null && m.ActivePlan.Name != m.ActivePlan.Id.ToString("D"));
                if (m.ActivePlan == null) return 1;
                ProcessRunner runner = new ProcessRunner(AppDomain.CurrentDomain.BaseDirectory);
                OperationResult<ProcessOutput> result = runner.Run(ReadOnlyCommand.ActiveScheme, 10000);
                if (!result.Success)
                {
                    Log("Read-only powercfg query failed: " + result.Error);
                    return 1;
                }
                string output = result.Value.StandardOutput;
                bool sameId = output.IndexOf(m.ActivePlan.Id.ToString("D"), StringComparison.OrdinalIgnoreCase) >= 0;
                bool sameName = output.Contains(m.ActivePlan.Name);
                Log("powercfg /getactivescheme: matching ID={0}, matching name={1}", sameId, sameName);
                OperationResult<BatteryInfo[]> telemetry = new WmiBatteryProbe().Read(m.HasBattery);
                Log("WMI={0}, packs={1}", telemetry.Error, telemetry.Success ? telemetry.Value.Length : 0);
                if (telemetry.Success)
                    foreach (BatteryInfo b in telemetry.Value)
                        Log("Design={0} Full={1} Health={2} Percent={3} PowerMW={4} VoltageMV={5} Cycles={6} NamePresent={7} VendorPresent={8}",
                            b.DesignCapacityMWh, b.FullChargeCapacityMWh, b.HealthPercent, b.Percent, b.PowerMW,
                            b.VoltageMV, b.CycleCount.HasValue ? b.CycleCount.ToString() : "unknown", b.Name != null, b.Manufacturer != null);
                if (m.HasBattery == true)
                {
                    OperationResult<BatteryReport> xml = runner.CollectBatteryReport(new BatteryReportParser());
                    if (!xml.Success) { Log("Report failed: {0}", xml.Error); return 1; }
                    Log("Report: batteries={0}, points={1}, days={2}", xml.Value.Batteries.Count, xml.Value.History.Count, xml.Value.Usage.Count);
                }
                return sameId && sameName ? 0 : 1;
            }
            if (args.Length != 0) return 2;
            root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".fixtures-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try { RunTests(); }
            finally { Directory.Delete(root, true); }
            Log("SelfTest: {0}/{1} passed", passed, total);
            return total > 0 && total == passed ? 0 : 1;
        }

        private static void Log(string format, params object[] args)
        {
            Console.WriteLine(Redactor.SafeText(string.Format(format, args)));
        }

        private static void Check(string title, Action test)
        {
            ++total;
            try
            {
                test();
                ++passed;
                Log("[PASS] {0}", title);
            }
            catch (Exception ex)
            {
                string detail = string.IsNullOrWhiteSpace(ex.Message) ? "" : " | " + Redactor.SafeText(ex.Message);
                Log("[FAIL] {0} | {1}{2}", title, ex.GetType().Name, detail);
            }
        }

        private static void Require(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException(reason);
        }

        private static T Value<T>(OperationResult<T> result)
        {
            Require(result.Success, result.Error.ToString());
            return result.Value;
        }

        private static string Folder()
        {
            return Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
        }

        private static void Send(Stream stream, byte[] bytes)
        {
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
        }

        private static int Child(string mode)
        {
            ReadOnlyCommand command;
            if (!Enum.TryParse(mode, out command)) return 2;
            string scratch = Path.GetFullPath(Environment.CurrentDirectory);
            string prefix = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".fixtures-");
            if (!scratch.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(scratch).StartsWith("PowerDesk-", StringComparison.Ordinal) ||
                scratch != Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)) return 3;
            File.WriteAllText(Path.Combine(scratch, "child.tmp"), "cleanup fixture");
            Stream output = Console.OpenStandardOutput();
            Stream error = Console.OpenStandardError();
            switch (command)
            {
                case ReadOnlyCommand.EchoChinese:
                    Send(output, Encoding.GetEncoding(936).GetBytes("电源计划"));
                    Send(error, Encoding.GetEncoding(936).GetBytes("电池"));
                    break;
                case ReadOnlyCommand.EchoEnglish:
                    Send(output, Encoding.GetEncoding(437).GetBytes("Power scheme: café"));
                    Send(error, Encoding.ASCII.GetBytes("No errors"));
                    break;
                case ReadOnlyCommand.EchoUtf8:
                    Send(output, Encoding.UTF8.GetBytes("节能 Battery"));
                    break;
                case ReadOnlyCommand.EchoUtf16:
                    Send(output, Encoding.Unicode.GetPreamble());
                    Send(output, Encoding.Unicode.GetBytes("平衡 Balanced"));
                    break;
                case ReadOnlyCommand.Flood:
                    Send(error, new byte[262144]);
                    Send(output, new byte[262144]);
                    break;
                case ReadOnlyCommand.Overflow:
                    Send(output, new byte[1024 * 1024 + 1]);
                    break;
                case ReadOnlyCommand.Sleep:
                    Thread.Sleep(30000);
                    break;
                case ReadOnlyCommand.Fail: return 17;
                case ReadOnlyCommand.InvalidUtf8Bom:
                    Send(output, new byte[] { 239, 187, 191, 0xE4, 0xBD });
                    break;
                case ReadOnlyCommand.InvalidUtf16Bom:
                    Send(output, new byte[] { 255, 254, 0x45 });
                    break;
                case ReadOnlyCommand.InvalidGbk:
                    Send(output, new byte[] { 0x81 });
                    break;
                case ReadOnlyCommand.OverflowError:
                    Send(error, new byte[1048577]);
                    Send(output, new byte[200000]);
                    break;
                case ReadOnlyCommand.BadStudyBytes:
                case ReadOnlyCommand.BadBatteryBytes:
                    bool sleep = command == ReadOnlyCommand.BadStudyBytes;
                    Encoding xml = sleep ? Encoding.Unicode : Encoding.UTF8;
                    string start = sleep ? "<SleepStudy><Session Type='Test" : "<BatteryReport><Batteries><Battery Id='Test";
                    string end = sleep ? "'/></SleepStudy>" : "'/></Batteries></BatteryReport>";
                    File.WriteAllBytes(sleep ? "sleep.xml" : "battery.xml",
                        xml.GetPreamble().Concat(xml.GetBytes(start)).Concat(sleep ?
                        new byte[] { 0, 0xd8 } : new byte[] { 0xfe }).Concat(xml.GetBytes(end)).ToArray());
                    break;
                case ReadOnlyCommand.SleepFixture:
                case ReadOnlyCommand.BrokenSleep:
                    File.WriteAllText("sleep.xml", command == ReadOnlyCommand.SleepFixture ?
                        "<SleepStudy><Session Type='Sleep'/></SleepStudy>" : "<SleepStudy>", Encoding.Unicode);
                    break;
                case ReadOnlyCommand.ReportFixture:
                case ReadOnlyCommand.BrokenReport:
                    File.WriteAllText("battery.xml", command == ReadOnlyCommand.ReportFixture ?
                        "<BatteryReport><Batteries><Battery><Id>Sample</Id></Battery></Batteries></BatteryReport>" :
                        "<BatteryReport><Batteries>", Encoding.Unicode);
                    break;
                default: return 2;
            }
            return 0;
        }

        private static void RunTests()
        {
            Check("Embedded asInvoker manifest and framework-only references", VerifyArtifacts);
            Check("Native status decoder", delegate
            {
                BatteryStatus noBattery = WindowsPowerProbe.DecodeBattery(128, 1, 255, uint.MaxValue);
                Require(noBattery.IsPresent == false && noBattery.OnAc == true && !noBattery.IsCharging.HasValue &&
                    !noBattery.Percent.HasValue && !noBattery.Remaining.HasValue, "no battery");
                BatteryStatus missing = WindowsPowerProbe.DecodeBattery(255, 255, 255, uint.MaxValue);
                Require(!missing.IsPresent.HasValue && !missing.OnAc.HasValue, "unknown interpreted as absent");
                BatteryStatus battery = WindowsPowerProbe.DecodeBattery(8, 1, 53, uint.MaxValue);
                Require(battery.IsCharging == true && battery.Percent == 53, "charge status");
            });
            CheckCapabilities();
            CheckRedactor();
            CheckSnapshots();
            CheckElevation();
            CheckProcesses();
            CheckParsers();
            CheckBatteries();
            CheckAudit();
            CheckTransactions();
            CheckAuditOne();
            CheckAuditTwo();
            CheckStress();
            CheckLocalization();
        }
    }
}
