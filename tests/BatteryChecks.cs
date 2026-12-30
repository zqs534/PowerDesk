using System;
using System.IO;
using System.Globalization;
using System.Threading;
using PowerDesk.Core;
using PowerDesk.Interop;
using PowerDesk.Parsers;
using Row = PowerDesk.Interop.WmiBatteryProbe.Row;

namespace PowerDesk.Tests
{
    internal static partial class Program
    {
        private static readonly IBatteryReportParser Parser = new BatteryReportParser();

        private static OperationResult<BatteryReport> Fixture(string name)
        {
            using (Stream data = typeof(Program).Assembly.GetManifestResourceStream("Fixtures." + name + ".xml"))
            using (StreamReader reader = new StreamReader(data))
            {
                OperationResult<BatteryReport> result = Parser.Parse(reader);
                reader.Peek(); // Throws if the parser took ownership, including on failure.
                return result;
            }
        }

        private sealed class ThrowingParser : IBatteryReportParser
        {
            public OperationResult<BatteryReport> Parse(TextReader input)
            {
                throw new IOException(@"C:\Users\DemoPrivate\Temp\OriginalDocument.xml");
            }
        }

        private static void CheckBatteries()
        {
            Check("2A: Win11 XML, reader ownership and 30-day window in zh-CN and en-US", delegate
            {
                CultureInfo saved = Thread.CurrentThread.CurrentCulture;
                try
                {
                    foreach (string locale in new[] { "zh-CN", "en-US" })
                    {
                        Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo(locale);
                        BatteryReport r = Value(Fixture("win11"));
                        Require(r.Batteries.Count == 1 && r.Batteries[0].Name == "PD-80" &&
                            r.Batteries[0].Manufacturer == "示例能源" && r.Batteries[0].HealthPercent == 90 &&
                            r.Batteries[0].CycleCount == 184 && r.GeneratedAt.Value.Hour == 10, "specifications");
                        Require(r.History.Count == 6 && r.History[0].Date.Day == 2 &&
                            r.History[5].FullChargeCapacityMWh == 72000, "window");
                    }
                }
                finally { Thread.CurrentThread.CurrentCulture = saved; }
            });

            Check("2A: daily DC time and energy, no double counting AC or weekly history", delegate
            {
                BatteryReport r = Value(Fixture("win11"));
                Require(r.Usage.Count == 3 && r.Usage[0].Date.Day == 28 && r.Usage[0].DischargeMWh == 30600 &&
                    r.Usage[1].ActiveOnBattery == TimeSpan.FromMinutes(105) && r.Usage[1].DischargeMWh == 21230 &&
                    r.Usage[2].ActiveOnBattery == TimeSpan.FromMinutes(90) && r.Usage[2].DischargeMWh == 24090, "daily");
            });

            Check("2A: midnight split preserves time without inventing energy per day", delegate
            {
                string input = "<BatteryReport><RecentUsage><UsageEntry LocalTimestamp='2026-04-28T23:30:00' " +
                    "Ac='0' EntryType='Active' Duration='PT1H15M' Discharge='15000'/></RecentUsage></BatteryReport>";
                BatteryReport r = Value(Parser.Parse(new StringReader(input)));
                Require(r.Usage.Count == 2 && r.Usage[0].ActiveOnBattery == TimeSpan.FromMinutes(30) &&
                    r.Usage[1].ActiveOnBattery == TimeSpan.FromMinutes(45) && !r.Usage[0].DischargeMWh.HasValue &&
                    !r.Usage[1].DischargeMWh.HasValue, "midnight attribution");
            });

            Check("2A: multiple batteries and unambiguous report matching", delegate
            {
                BatteryReport r = Value(Fixture("multiple"));
                Require(r.Batteries.Count == 2 && r.Batteries[0].HealthPercent == 80 && r.Batteries[1].HealthPercent == 95,
                    "per-pack health");
                BatteryInfo[] data = BatteryInfo.Combine(true, new[] {
                    new BatteryInfo { Name = "Display", PowerMW = -3100 }, new BatteryInfo { Name = "Base" } }, r);
                Require(data[0].CycleCount == 42 && data[1].CycleCount == 267 && data[0].PowerMW == -3100, "wrong match");
                Require(BatteryInfo.Combine(true, new BatteryInfo[0], r).Length == 2, "report fallback lost packs");
            });

            Check("2A: missing cycles, empty fields, no history, single point and sentinel values", delegate
            {
                BatteryReport empty = Value(Fixture("missing"));
                BatteryReport one = Value(Fixture("single"));
                Require(!empty.Batteries[0].CycleCount.HasValue && !empty.Batteries[0].HealthPercent.HasValue &&
                    empty.History.Count == 0 && empty.Usage.Count == 0 && !one.Batteries[0].CycleCount.HasValue &&
                    one.History.Count == 1 && one.History[0].FullChargeCapacityMWh == 41000, "missing data");
            });

            Check("2A: malformed, empty, wrong schema and DTD denied without raw details", delegate
            {
                OperationResult<BatteryReport> broken = Fixture("broken");
                Require(!broken.Success && broken.Error == ErrorCode.InvalidInput && broken.Value == null, "partial data");
                foreach (string secret in new[] { "LAB-SECRET", "DemoPrivate", "OriginalDocument", "Users", "Temp", "<", "CycleCount" })
                    Require(!broken.Message.Contains(secret), "unsafe message");
                foreach (string text in new[] { "", "<BatteryReport/>", "<Other/>",
                    "<BatteryReport xmlns='wrong'><Batteries><Battery><Id>test</Id></Battery></Batteries></BatteryReport>",
                    "<!DOCTYPE BatteryReport [<!ENTITY e 'text'>]><BatteryReport><Batteries><Battery><Id>&e;</Id></Battery></Batteries></BatteryReport>" })
                    Require(!Parser.Parse(new StringReader(text)).Success, "unsafe XML");
            });

            Check("2A: desktop suppresses stale report and WMI, invalid health stays unknown", delegate
            {
                Require(Value(new WmiBatteryProbe().Read(false)).Length == 0 &&
                    BatteryInfo.Combine(false, new[] { new BatteryInfo() }, Value(Fixture("win11"))).Length == 0, "desktop");
                foreach (long design in new long[] { -1, 0, 1, uint.MaxValue })
                    Require(!new BatteryInfo { DesignCapacityMWh = design, FullChargeCapacityMWh = 44000 }.HealthPercent.HasValue,
                        "invalid calculation");
            });

            Check("2A: WMI by instance, charge/discharge, inactive packs, relative units and fallback", delegate
            {
                Row[] raw = {
                    new Row { {"InstanceName","X"}, {"Active",false}, {"CycleCount",88} },
                    new Row { {"InstanceName","B"}, {"Capabilities",0x80000000u}, {"DesignedCapacity",50000} },
                    new Row { {"InstanceName","A"}, {"Capabilities",0x80000000u}, {"Charging",true}, {"ChargeRate",3000} },
                    new Row { {"InstanceName","b"}, {"Voltage",12800}, {"Discharging",true}, {"DischargeRate",2200} },
                    new Row { {"InstanceName","B"}, {"FullChargedCapacity",45000}, {"CycleCount",123} },
                    new Row { {"InstanceName","C"}, {"Capabilities",0x40000000u}, {"DesignedCapacity",100},
                        {"Charging",true}, {"ChargeRate",50}, {"Voltage",uint.MaxValue}, {"CycleCount",0} }
                };
                BatteryInfo[] data = WmiBatteryProbe.Assemble(raw, new Row[0]);
                Require(data.Length == 3 && data[0].PowerMW == 3000 && data[1].PowerMW == -2200 &&
                    data[1].VoltageMV == 12800 && data[1].HealthPercent == 90 && data[1].CycleCount == 123 &&
                    data[2].RelativeCapacity && !data[2].PowerMW.HasValue && !data[2].DesignCapacityMWh.HasValue &&
                    !data[2].VoltageMV.HasValue && !data[2].CycleCount.HasValue, "merge");
                data = WmiBatteryProbe.Assemble(new Row[0], new[] { new Row { {"Name","Backup"},
                    {"DesignCapacity",60000}, {"FullChargeCapacity",54000}, {"EstimatedChargeRemaining",56} } });
                Require(data.Length == 1 && data[0].Percent == 56 && data[0].HealthPercent == 90 &&
                    !data[0].VoltageMV.HasValue, "Win32 fallback");
            });

            Check("2A: report subprocess cleans up after success, truncation and parser exceptions", delegate
            {
                string directory = Folder();
                ProcessRunner runner = new ProcessRunner(directory);
                Require(Value(runner.CollectFixture(false, Parser)).Batteries.Count == 1 &&
                    Directory.GetFileSystemEntries(directory).Length == 0, "success leak");
                Require(!runner.CollectFixture(true, Parser).Success &&
                    Directory.GetFileSystemEntries(directory).Length == 0, "invalid report leak");
                OperationResult<BatteryReport> failed = runner.CollectFixture(false, new ThrowingParser());
                Require(!failed.Success && !failed.Message.Contains("DemoPrivate") &&
                    Directory.GetFileSystemEntries(directory).Length == 0, "exception leak");
            });

            Check("2A: LocalScanTime without ScanTime parses with local timezone offset", delegate
            {
                const string xml = "<BatteryReport xmlns='http://schemas.microsoft.com/battery/2012'>" +
                    "<ReportInformation><LocalScanTime>2026-04-30T18:00:00</LocalScanTime></ReportInformation>" +
                    "<Batteries><Battery><Id>LocalPack</Id></Battery></Batteries></BatteryReport>";
                BatteryReport r = Value(Parser.Parse(new StringReader(xml)));
                DateTimeOffset expected = DateTimeOffset.Parse("2026-04-30T18:00:00",
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal);
                Require(r.GeneratedAt.HasValue && r.GeneratedAt.Value.EqualsExact(expected), "local offset lost");
            });
        }
    }
}
