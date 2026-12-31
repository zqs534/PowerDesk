using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PowerDesk.Core;
using PowerDesk.Elevation;
using PowerDesk.Interop;
using PowerDesk.Parsers;
using PowerDesk.Safety;

namespace PowerDesk.Tests
{
    internal static partial class Program
    {
        private static string Data(string name)
        {
            using (Stream s = typeof(Program).Assembly.GetManifestResourceStream("Fixtures." + name))
            using (StreamReader r = new StreamReader(s)) return r.ReadToEnd();
        }

        private static SleepSession[] Study(string name)
        {
            using (StringReader r = new StringReader(Data("sleep-" + name + ".xml")))
            {
                var parsed = Value(new SleepStudyParser().Parse(r));
                r.Peek();
                return parsed.ToArray();
            }
        }

        private static void CheckAudit()
        {
            Check("2B: Windows SleepStudy namespace, scenario timestamps, signed drain and top blockers", delegate
            {
                SleepSession[] sessions = Study("en");
                SleepSession s = sessions[0];
                Require(sessions.Length == 2 && s.Start.Value.Hour == 5 && s.End.Value.Hour == 7 &&
                    s.Duration == TimeSpan.FromHours(2) && s.EnergyChangeMWh == -1625 && s.EnergyChangePercent == -2.5 &&
                    s.DripsPercent == 75 && s.HighDrain && s.LowDrips && s.Offenders.Count == 3 &&
                    s.Offenders[0].Name == "Audio" && s.Offenders[1].ActivePercent == 10 &&
                    sessions[1].DripsPercent == 95 && sessions[1].EnergyChangeMWh == -2080 && !sessions[1].HighDrain, "schema");
            });
            Check("2B: Chinese session, offset, microseconds, DRIPS and absent fields", delegate
            {
                SleepSession[] s = Study("zh");
                Require(s.Length == 2 && s[0].Duration == TimeSpan.FromHours(1) && s[0].Start.Value.Offset.Hours == 8 &&
                    s[0].EnergyChangeMWh == -600 && s[0].EnergyChangePercent == -1.2 && s[0].DripsPercent == 76.5 &&
                    s[0].Offenders[0].ActiveTime == TimeSpan.FromMinutes(9) && s[0].Offenders[0].Type == "设备" &&
                    s[1].Duration == null && s[1].EnergyChangeMWh == null && s[1].DripsPercent == null, "fallback");
            });
            Check("2B: nested sleep summaries cannot add sessions or attribute blockers to their parent", delegate
            {
                string xml = "<SleepStudy><ScenarioInstance Type='Sleep' Duration='PT2H'>" +
                    "<TopBlockers><TopBlocker Name='Parent' ActiveTime='PT12M'/></TopBlockers>" +
                    "<Sessions><SleepSession Duration='PT1H' EnergyChangePercent='-5'>" +
                    "<Offender Name='Child'/></SleepSession></Sessions>" +
                    "<OsStateInstance><TopBlocker Name='Segment'/></OsStateInstance></ScenarioInstance>" +
                    "<Sessions><Session Type='S3' Duration='PT30M'/></Sessions></SleepStudy>";
                var data = Value(new SleepStudyParser().Parse(new StringReader(xml)));
                Require(data.Count == 2 && data.All(s => !s.HighDrain) && data.Any(s => s.Type == "S3"), "nested session");
                Offender top = data.Single(s => s.Type == "Sleep").Offenders.Single();
                Require(top.Name == "Parent" && top.ActivePercent == 10, "nested blocker");
            });
            Check("2B: overflowing XML durations fall back to valid aliases or unknown", delegate
            {
                string xml = "<SleepStudy><Session Type='Sleep' Duration='P99999999D' DurationSeconds='3600'>" +
                    "<Offender ActiveTime='P99999999D' ActiveTimeSeconds='900'/></Session>" +
                    "<Session Type='S3' Duration='P99999999D'/></SleepStudy>";
                var data = Value(new SleepStudyParser().Parse(new StringReader(xml)));
                var sleep = data.Single(s => s.Type == "Sleep");
                Require(sleep.Duration == TimeSpan.FromHours(1) && sleep.Offenders.Single().ActivePercent == 25 &&
                    data.Single(s => s.Type == "S3").Duration == null, "duration fallback");
            });
            Check("2B: S3, empty sessions and relative capacity never manufacture energy", delegate
            {
                SleepSession s = Study("s3").Single();
                Require(s.Type == "S3" && s.DripsPercent == null && s.Offenders.Count == 0 && Study("empty").Length == 0, "S3");
                Require(Value(new SleepStudyParser().Parse(new StringReader("<SleepStudy><RelativeCapacity>true</RelativeCapacity>" +
                    "<Session EnergyDrain='90'/></SleepStudy>"))).Single().EnergyChangeMWh == null, "relative");
            });
            Check("2B: DTD, truncated, trailing XML, wrong root and caller reader ownership", delegate
            {
                foreach (string text in new[] { Data("sleep-cut.xml"), Data("sleep-dtd.xml"), "", "<Other/>",
                    "<SleepStudy/><SleepStudy/>", "<SleepStudy xmlns='urn:other'/>" })
                using (StringReader reader = new StringReader(text))
                {
                    var r = new SleepStudyParser().Parse(reader);
                    Require(r.Error == ErrorCode.InvalidInput && !r.Message.Contains("sensitive"), "schema accepted");
                    reader.Peek();
                }
            });
            Check("2B: sleep XML subprocess deletes reports on success and parser failure", delegate
            {
                string folder = Folder();
                ProcessRunner runner = new ProcessRunner(folder);
                Require(Value(runner.SleepFixture(false, new SleepStudyParser())).Count == 1 &&
                    !runner.SleepFixture(true, new SleepStudyParser()).Success && Directory.GetFileSystemEntries(folder).Length == 0 &&
                    runner.Run(ReadOnlyCommand.SleepXml, 10).Error == ErrorCode.InvalidInput, "scratch");
            });
            PowerRequestsParser parser = new PowerRequestsParser();
            foreach (string lang in new[] { "en", "zh" })
            {
                Check("2B: " + lang + " requests, localized empty groups and caller stream", delegate
                {
                    using (StringReader reader = new StringReader(Data("requests-" + lang + ".txt")))
                    {
                        var p = Value(parser.Parse(reader));
                        Require(p.Count == 4 && p[0].Kind == RequestKind.Display && p[0].OwnerKind == RequestOwner.Process &&
                            p[1].OwnerKind == RequestOwner.Driver && p[2].Kind == RequestKind.Execution &&
                            p[2].OwnerKind == RequestOwner.Service && p[3].Kind == RequestKind.LegacyKernelCaller, "requests");
                        reader.Peek();
                    }
                });
                Check("2B: " + lang + " lastwake filters instance paths and vendor", delegate
                {
                    using (StringReader reader = new StringReader(Data("wake-" + lang + ".txt")))
                    {
                        WakeHistory h = Value(parser.ParseLastWake(reader));
                        Require(h.Count == 1 && h.SourceCount == 1 && h.Sources.Length == 2 && h.Sources[1].StartsWith("USB"), "lastwake");
                        reader.Peek();
                    }
                });
                Check("2B: " + lang + " wake_armed exact names and caller ownership", delegate
                {
                    using (StringReader reader = new StringReader(Data("devices-" + lang + ".txt")))
                    {
                        string[] names = Value(parser.ParseDevices(reader));
                        Require(names.Length == 3 && names[0].StartsWith("USB") && names[2].EndsWith("(002)"), "devices");
                        reader.Peek();
                    }
                });
            }
            Check("2B: empty categories, unknown output, no history and interrupted device query", delegate
            {
                Require(Value(parser.Parse(new StringReader("AWAYMODE:\nNone.\n执行:\n无。"))).Count == 0 &&
                    Value(parser.Parse(new StringReader("PERFBOOST:\n[PROCESS] A\nAWAYMODE:\n[DRIVER] B"))).Count == 2 &&
                    !parser.Parse(new StringReader("access denied")).Success && !parser.Parse(new StringReader("DISPLAY:")).Success &&
                    Value(parser.ParseLastWake(new StringReader("唤醒历史记录计数 - 0"))).Count == 0 &&
                    !parser.ParseLastWake(TextReader.Null).Success && !parser.ParseDevices(TextReader.Null).Success &&
                    Value(parser.ParseDevices(new StringReader("NONE"))).Length == 0, "confusing unknown and empty");
            });
            Check("2B: bounded typed replies omit reasons, user paths and raw markup", delegate
            {
                ReportChannel source = new ReportChannel { Sessions = Study("en"),
                    Requests = Value(parser.Parse(new StringReader("SYSTEM:\n[PROCESS] C:\\Users\\Demo\\Viewer.exe\nPRIVATE"))).ToArray() };
                source.Sessions[0].Offenders[0].Name = "SSID: PrivateNet";
                foreach (var action in new[] { ElevationAction.SleepStudy, ElevationAction.Requests })
                {
                    byte[] data = source.Encode(action);
                    string text = Encoding.UTF8.GetString(data);
                    Require(!text.Contains("PrivateNet") && !text.Contains("Demo") && !text.Contains("PRIVATE") && !text.Contains("<"), "leak");
                    ReportChannel copy = ReportChannel.Decode(action, data);
                    if (action == ElevationAction.SleepStudy)
                        Require(copy.Sessions[0].DripsPercent == 75 && copy.Sessions[0].Offenders.Count == 3, "sessions");
                    else Require(copy.Requests[0].Owner == "Viewer.exe" && copy.Requests[0].Reason == null, "reason");
                    bool denied = false;
                    try { ReportChannel.Decode(action, data.Take(data.Length - 1).ToArray()); }
                    catch (IOException) { denied = true; }
                    Require(denied, "truncated payload");
                }
            });
            foreach (bool json in new[] { false, true })
                Check("2B: " + (json ? "JSON" : "Markdown") + " diagnostic projection and disk export", delegate
                {
                    string secret = @"C:\Users\Alice\ALICE~1\PRIVATE.txt SSID: HouseNet LAB-99 <SleepStudy>";
                    Diagnostics d = new Diagnostics
                    {
                        Batteries = new[] { new BatteryInfo { Name = secret, DesignCapacityMWh = 100, FullChargeCapacityMWh = 80 } },
                        Sessions = Study("en"), Requests = new[] { new PowerRequest { Owner = secret, Reason = secret, Kind = RequestKind.System } },
                        Armed = new[] { secret }, Wake = new WakeHistory { Count = 1, Sources = new[] { secret } },
                        Events = new[] { new PowerEvent { Id = 507, Time = DateTimeOffset.UtcNow } }
                    };
                    d.Sessions[0].Type = secret;
                    d.Sessions[0].Offenders[0].Name = d.Sessions[0].Offenders[0].Type = secret;
                    string path = Path.Combine(Folder(), json ? "report.json" : "report.md");
                    d.Export(path, json);
                    string text = File.ReadAllText(path);
                    Require(text == d.Render(json, new Redactor("Alice", "LAB-99")) && text.Contains("Source-") &&
                        text.Contains("80") && text.Contains("507") && text.Contains("-1625") && text.Contains("dripsPct") &&
                        (json ? text.StartsWith("{") && text.Contains("\"sessions\":[") : text.StartsWith("# PowerDesk")), "diagnostic");
                    foreach (string leak in new[] { "Alice", "LAB-99", "Users", "PRIVATE", "HouseNet", "SSID", "~1", "SleepStudy", "Audio" })
                        Require(!text.Contains(leak), "leak");
                });
            Check("2B: short/common identities do not break diagnostic exports or hardware labels", delegate
            {
                Diagnostics d = new Diagnostics
                {
                    Batteries = new[] { new BatteryInfo { Name = "Pack1", DesignCapacityMWh = 50000, FullChargeCapacityMWh = 45000 } },
                    Sessions = Study("en"),
                    Requests = new[] { new PowerRequest { Kind = RequestKind.System, OwnerKind = RequestOwner.Process, Owner = "App.exe" } },
                    Armed = new[] { "Dell Precision Touchpad" },
                    Wake = new WakeHistory { Count = 1, SourceCount = 1, Sources = new[] { "Device" } },
                    Events = new[] { new PowerEvent { Id = 507, Time = DateTimeOffset.UtcNow } }
                };
                foreach (var pair in new[] { new[] { "pc", "DESK" }, new[] { "dev", "DELL" }, new[] { "tim", "HP" }, new[] { "id", "TIME" } })
                {
                    Redactor r = new Redactor(pair[0], pair[1]);
                    string md = d.Render(false, r);
                    string js = d.Render(true, r);
                    Require(md.StartsWith("# PowerDesk") && md.Contains("healthPct") && js.StartsWith("{") && js.Contains("\"device\""),
                        "export failed for " + pair[0] + "/" + pair[1]);
                }
                Redactor shortRedactor = new Redactor("pc", "DESK");
                Require(shortRedactor.Redact("healthPct PowerDesk device") == "healthPct PowerDesk device" &&
                    shortRedactor.Redact(@"DOMAIN\pc on DESK") == @"DOMAIN\███ on ███", "word boundary");
                Require(Redactor.HardwareLabel("Dell Precision Touchpad") == "Dell Precision Touchpad", "hardware label");
            });
            Check("2B: Wi-Fi adapter names survive Redactor.Label, ReportChannel and device inventory while SSIDs stay masked", delegate
            {
                string nic = "Intel(R) Wi-Fi 6E AX211 160MHz";
                string nic2 = "Realtek 8852BE Wireless LAN WiFi 6 PCI-E NIC";
                Require(Redactor.Label(nic) == nic && Redactor.OwnerLabel(nic) == nic &&
                    Redactor.Label(nic2) == nic2 && Redactor.HardwareLabel(nic) == nic, "Wi-Fi NIC masked");
                foreach (string net in new[] { "SSID: HomeNet", "Wi-Fi 名称: HomeNet", "WiFi name: Office", "无线网络名称: Guest" })
                    Require(Redactor.Label(net) == "███", "network name leaked");
                SleepSession session = new SleepSession { Type = "Modern Standby", Duration = TimeSpan.FromHours(1), DripsPercent = 70 };
                session.Offenders.Add(new Offender { Name = nic, Type = "Device", ActiveTime = TimeSpan.FromMinutes(10), ActivePercent = 16 });
                ReportChannel ch = new ReportChannel { Sessions = new[] { session },
                    Requests = new[] { new PowerRequest { Kind = RequestKind.System, OwnerKind = RequestOwner.Driver, Owner = nic } } };
                ReportChannel decodedSleep = ReportChannel.Decode(ElevationAction.SleepStudy, ch.Encode(ElevationAction.SleepStudy));
                ReportChannel decodedReq = ReportChannel.Decode(ElevationAction.Requests, ch.Encode(ElevationAction.Requests));
                Require(decodedSleep.Sessions[0].Offenders[0].Name == nic && decodedReq.Requests[0].Owner == nic, "channel masked Wi-Fi");
                var inv = new DeviceInventory { Armed = new[] { nic }, All = new[] { nic }, Programmable = new[] { nic } };
                uint state;
                Require(DeviceInventory.SafeName(nic) && inv.Resolve(DeviceInventory.Key(nic), out state) == nic && state == 1, "inventory");
            });
            Check("2B: SleepStudy >365d span, alias fallback and ReportChannel ReadStamp bounds", delegate
            {
                string xml = "<SleepStudy><Sessions>" +
                    "<Session Type='Sleep' EntryTimestamp='2020-01-01T00:00:00Z' ExitTimestamp='2026-05-01T00:00:00Z' DripsPercent='90'/>" +
                    "<Session Type='Modern Standby' EntryTimestamp='0' EntryTimestampLocal='2026-05-04T22:00:00+08:00' " +
                    "ExitTimestamp='N/A' ExitTimestampLocal='2026-05-05T00:00:00+08:00' " +
                    "DripsPercent='N/A' LowPowerStatePercent='82.5' EnergyChangeMWh='N/A' EnergyChange='-500' " +
                    "EntryFullCapacity='-1' EntryFullChargeCapacity='50000'/>" +
                    "<Session Type='Sleep' EntryTimestamp='0001-01-01T00:00:00Z' Duration='PT1H'/>" +
                    "</Sessions></SleepStudy>";
                SleepSession[] parsed = Value(new SleepStudyParser().Parse(new StringReader(xml))).ToArray();
                Require(parsed.Length == 3, "session count");
                ReportChannel roundtrip = ReportChannel.Decode(ElevationAction.SleepStudy,
                    new ReportChannel { Sessions = parsed }.Encode(ElevationAction.SleepStudy));
                SleepSession fallback = roundtrip.Sessions.Single(s => s.DripsPercent == 82.5);
                Require(fallback.Duration == TimeSpan.FromHours(2) && fallback.EnergyChangeMWh == -500 &&
                    fallback.EnergyChangePercent == -1, "alias fallback");
                SleepSession jump = roundtrip.Sessions.Single(s => s.DripsPercent == 90);
                Require(jump.End == null && jump.Duration == null, ">365d span not cleared");
                // Out-of-range ReadStamp ticks must throw InvalidDataException and map to Integrity in broker.
                byte[] badTicks;
                using (MemoryStream ms = new MemoryStream())
                using (BinaryWriter w = new BinaryWriter(ms))
                {
                    w.Write(1); w.Write(-2L); w.Write(-1L); w.Write(-1L);
                    w.Write((ushort)5); w.Write(Encoding.UTF8.GetBytes("Sleep"));
                    w.Write(long.MinValue); w.Write(-101.0); w.Write(-101.0); w.Write(0);
                    badTicks = ms.ToArray();
                }
                bool invalidData = false;
                try { ReportChannel.Decode(ElevationAction.SleepStudy, badTicks); }
                catch (InvalidDataException) { invalidData = true; }
                Require(invalidData, "bad ticks did not throw InvalidDataException");
                var badReply = ElevationBroker.Simulate(ElevationAction.SleepStudy, (nonce, action) =>
                    ElevationBroker.SimulateReply(nonce, action, new ReportChannel
                    {
                        Sessions = new[] { new SleepSession { DripsPercent = -1 } }
                    }, false));
                Require(badReply.Error == ErrorCode.Integrity, "decode failure did not map to Integrity");
            });
            Check("2B: powercfg requests tolerates colon/[tag] reason lines and all_devices tolerates control chars in unrelated entries", delegate
            {
                string reqText = "DISPLAY:\n[PROCESS] Video.exe\nPlaying audio:\n[Audio] Active stream\nSystem: keep awake\n" +
                    "SYSTEM:\n[DRIVER] Audio\nWindows Update:\nAWAYMODE:\nNone.";
                var parsedReq = Value(parser.Parse(new StringReader(reqText)));
                Require(parsedReq.Count == 2 && parsedReq[0].Owner == "Video.exe" && parsedReq[1].Owner == "Audio", "reason broke requests");
                string devText = "USB Keyboard\nBroken\tDriver\nIntel(R) Wi-Fi 6E AX211 160MHz";
                string[] all = Value(parser.ParseDevices(new StringReader(devText)));
                var inv = new DeviceInventory { All = all, Programmable = all, Armed = new[] { "USB Keyboard", "Intel(R) Wi-Fi 6E AX211 160MHz" } };
                var eligible = inv.Eligible().Select(p => p.Key).ToArray();
                Require(eligible.Length == 2 && eligible.Contains("USB Keyboard") && eligible.Contains("Intel(R) Wi-Fi 6E AX211 160MHz") &&
                    !eligible.Contains("Broken\tDriver"), "unrelated control-char device poisoned inventory");
            });
        }
    }
}
