using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using PowerDesk.Core;
using PowerDesk.Interop;
using PowerDesk.Parsers;
using PowerDesk.Safety;

namespace PowerDesk.Tests
{
    internal static partial class Program
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindResource(IntPtr module, IntPtr name, IntPtr type);
        [DllImport("kernel32.dll")]
        private static extern IntPtr LoadResource(IntPtr module, IntPtr resource);
        [DllImport("kernel32.dll")]
        private static extern IntPtr LockResource(IntPtr resource);
        [DllImport("kernel32.dll")]
        private static extern uint SizeofResource(IntPtr module, IntPtr resource);
        [DllImport("kernel32.dll")]
        private static extern bool FreeLibrary(IntPtr module);

        private static void VerifyArtifacts()
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PowerDesk.exe");
            Assembly app = Assembly.ReflectionOnlyLoadFrom(path);
            string[] allowed = { "mscorlib", "System", "System.Core", "System.Xml", "System.Xml.Linq",
                "WindowsBase", "System.Xaml", "PresentationCore", "PresentationFramework", "System.Management" };
            Require(app.GetReferencedAssemblies().All(reference => allowed.Contains(reference.Name)), "external reference");
            Require(app.GetManifestResourceNames().Contains("PowerDesk.MainWindow.xaml"), "missing WPF resource");
            Require(!Assembly.GetExecutingAssembly().GetReferencedAssemblies().Any(reference =>
                reference.Name.StartsWith("Presentation", StringComparison.Ordinal)), "headless runner references UI");
            IntPtr module = LoadLibraryEx(path, IntPtr.Zero, 2); // LOAD_LIBRARY_AS_DATAFILE
            Require(module != IntPtr.Zero, "cannot load resources");
            try
            {
                IntPtr resource = FindResource(module, new IntPtr(1), new IntPtr(24)); // RT_MANIFEST
                Require(resource != IntPtr.Zero, "manifest missing");
                IntPtr data = LockResource(LoadResource(module, resource));
                int count = checked((int)SizeofResource(module, resource));
                Require(data != IntPtr.Zero && count > 0, "manifest not readable");
                byte[] bytes = new byte[count];
                Marshal.Copy(data, bytes, 0, count);
                XElement level = XElement.Load(new MemoryStream(bytes)).Descendants(
                    XNamespace.Get("urn:schemas-microsoft-com:asm.v3") + "requestedExecutionLevel").Single();
                Require((string)level.Attribute("level") == "asInvoker" &&
                    (string)level.Attribute("uiAccess") == "false", "elevation requested on startup");
            }
            finally { FreeLibrary(module); }
        }

        private sealed class FixtureProbe : IMachineProbe
        {
            public bool Restricted;
            public OperationResult<BatteryStatus> ReadBattery()
            {
                if (Restricted) throw new UnauthorizedAccessException();
                return OperationResult<BatteryStatus>.Ok(WindowsPowerProbe.DecodeBattery(128, 1, 255, uint.MaxValue));
            }

            public OperationResult<bool> ReadAdministrator()
            {
                if (Restricted) throw new UnauthorizedAccessException();
                return OperationResult<bool>.Ok(false);
            }

            public OperationResult<bool> ReadModernStandby()
            {
                return OperationResult<bool>.Fail(ErrorCode.Unavailable, "unsupported host");
            }

            public OperationResult<PowerPlan> ReadActivePlan()
            {
                return OperationResult<PowerPlan>.Ok(new PowerPlan(Original, "Test Plan"));
            }
        }

        private static void CheckCapabilities()
        {
            Check("No battery and standard user", delegate
            {
                MachineCapabilities m = MachineCapabilities.Detect(new FixtureProbe());
                Require(m.HasBattery == false && m.MachineType == "Desktop" && m.Privilege == "Standard" &&
                    m.IsAdministrator == false && !m.SupportsModernStandby.HasValue && m.ActivePlan.Id == Original, "fallback");
            });

            Check("Denied probes remain unknown, independent probes survive", delegate
            {
                MachineCapabilities m = MachineCapabilities.Detect(new FixtureProbe { Restricted = true });
                Require(!m.HasBattery.HasValue && !m.IsAdministrator.HasValue && m.Privilege == "Unknown" &&
                    m.MachineType == "Unknown" && m.ActivePlan.Name == "Test Plan", "unknown treated as known");
            });
        }

        private static void CheckRedactor()
        {
            Redactor redactor = new Redactor("Ana.Li+", "Lab-PC09");
            Check("Redactor: user, host, full and 8.3 paths", delegate
            {
                string[] samples = { "ana.LI+", @"DOMAIN\Ana.Li+", @"\\LAB-pc09\share", "访客 Ana.Li+",
                    @"C:\Users\Someone Else\Private Files\a.txt", @"d:/USERS/测试用户/Desktop",
                    @"C:\Users\ANA~1\SECRET~2.TXT", @"C:\DOCUME~1\ALTERN~1\NOTES.DOC",
                    @"NAME~12\PRIVATE.TXT", @"C:\\Users\\Unknown\\Secret", @"D:\用户\用户甲\私人" };
                foreach (string sample in samples)
                {
                    string result = redactor.Redact(sample);
                    Require(result.Contains("███"), "unmasked identity or path");
                    foreach (string leak in new[] { "ana.li+", "Lab-PC09", "Someone", "Private", "测试用户",
                        "Users", "Secret", "Unknown", "DOCUME", "NAME~", "NOTES", "用户甲", "私人", "~1", "~2" })
                        Require(result.IndexOf(leak, StringComparison.OrdinalIgnoreCase) == -1, "path leak");
                }
                Require(redactor.Redact("energy 42%") == "energy 42%", "unrelated text changed");
            });

            Check("Redactor: multiline SSIDs and standalone DOS names", delegate
            {
                string input = "<SSID>\r\n<name>HiddenNet</name>\r\n</SSID>\r\n" +
                    "SSID :\nSecondNet\nTEMPUS~1\r\nSSID 名称：ThirdNet\nPower OK";
                string output = redactor.Redact(input);
                Require(!output.Contains("Net") && !output.Contains("TEMPUS") && output.Contains("Power OK"),
                    "multiline or short name leak");
            });

            Check("Redactor: SSIDs, Chinese/English labels, deterministic output", delegate
            {
                string input = string.Join("\r\n", "SSID 1 : Cafe_Alpha", "ssid=Home-5G", "SSID：家里网络",
                    "SSID name : \"Office WiFi\"", "Wi-Fi 名称：隐藏无线网", "{\"SSID\": \"Near Lab\"}",
                    "<SSID>Wireless</SSID>", "网络名称: Guest", "Power OK");
                string output = redactor.Redact(input);
                foreach (string leak in new[] { "Cafe", "Home", "家里", "Office", "隐藏", "Near", "Wireless", "Guest" })
                    Require(!output.Contains(leak), "SSID leak");
                Require(output.Contains("Power OK") && redactor.Redact(input) == output &&
                    redactor.Redact(output) == output, "unstable redaction");
            });

            Check("Redactor: NT device paths, punctuated 8.3 names and self-closing XML network tags", delegate
            {
                string nt = @"Process \Device\HarddiskVolume3\Users\OtherPerson\Private\tool.exe active";
                string ntMasked = redactor.Redact(nt);
                Require(!ntMasked.Contains("OtherPerson") && !ntMasked.Contains("Private") && !ntMasked.Contains("HarddiskVolume"), "NT path leak");
                foreach (string shortSample in new[] { "'ALICE~1'", "(TEMPUS~1)", "[DOCUME~1]", "SECRET~1,", "dir=NAME~1;" })
                {
                    string masked = redactor.Redact(shortSample);
                    Require(!masked.Contains("~1") && masked.Contains("███"), "punctuated 8.3 leak");
                }
                string selfClosing = "<SSID name=\"HomeSecret\"/>\r\nPower OK";
                string scMasked = redactor.Redact(selfClosing);
                Require(!scMasked.Contains("HomeSecret") && scMasked.Contains("Power OK"), "self-closing SSID swallowed tail");
            });
        }

        private static void CheckParsers()
        {
            Check("Parser contracts explicitly report NotImplemented", delegate
            {
                ParserStub stub = new ParserStub();
                Require(((IBatteryReportParser)stub).Parse(TextReader.Null).Error == ErrorCode.NotImplemented &&
                    ((ISleepStudyParser)stub).Parse(TextReader.Null).Error == ErrorCode.NotImplemented &&
                    ((IPowerRequestsParser)stub).Parse(TextReader.Null).Error == ErrorCode.NotImplemented, "false success");
            });
        }
    }
}
