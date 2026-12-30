using System;
using System.Diagnostics;
using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PowerDesk.Core;
using PowerDesk.Parsers;
using PowerDesk.Safety;

namespace PowerDesk.Interop
{
    internal enum ReadOnlyCommand
    {
        ActiveScheme = 1,
        BatteryXml, SleepXml, Requests, LastWake, Armed, Programmable, AllDevices, Schemes,
#if SELFTEST
        EchoChinese, EchoEnglish, EchoUtf8, EchoUtf16, Flood, Overflow, Sleep, Fail, ReportFixture, BrokenReport,
        SleepFixture, BrokenSleep, InvalidUtf8Bom, InvalidUtf16Bom, InvalidGbk, OverflowError, BadStudyBytes, BadBatteryBytes
#endif
    }

    internal sealed class ProcessOutput
    {
        internal readonly string StandardOutput;
        internal readonly string StandardError;

        internal ProcessOutput(string stdout, string stderr)
        {
            StandardOutput = stdout;
            StandardError = stderr;
        }
    }

    internal sealed class ProcessRunner
    {
        private const int Limit = 1024 * 1024;
        private readonly string tempRoot;
        private readonly CancellationToken cancellation;
        internal int? ProcessId { get; private set; }

        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern uint GetOEMCP();

        internal ProcessRunner() : this(Path.GetTempPath()) { }
        internal ProcessRunner(string directory) : this(directory, CancellationToken.None) { }
        internal ProcessRunner(string directory, CancellationToken cancellation)
        {
            tempRoot = Path.GetFullPath(directory);
            this.cancellation = cancellation;
        }

        private static ProcessStartInfo StartInfo(ReadOnlyCommand command)
        {
            string exe = Path.Combine(Environment.SystemDirectory, "powercfg.exe");
            switch (command)
            {
                case ReadOnlyCommand.LastWake: return new ProcessStartInfo(exe, "/lastwake");
                case ReadOnlyCommand.Armed: return new ProcessStartInfo(exe, "/devicequery wake_armed");
                case ReadOnlyCommand.Programmable: return new ProcessStartInfo(exe, "/devicequery wake_programmable");
                case ReadOnlyCommand.AllDevices: return new ProcessStartInfo(exe, "/devicequery all_devices");
                case ReadOnlyCommand.Schemes: return new ProcessStartInfo(exe, "/list");
                case ReadOnlyCommand.Requests: return new ProcessStartInfo(exe, "/requests");
                case ReadOnlyCommand.SleepXml: return new ProcessStartInfo(exe, "/sleepstudy /xml /output");
            }
            if (command == ReadOnlyCommand.ActiveScheme)
                return new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), "/getactivescheme");
            if (command == ReadOnlyCommand.BatteryXml)
                return new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"),
                    "/batteryreport /xml /output battery.xml");
#if SELFTEST
            if (Enum.IsDefined(typeof(ReadOnlyCommand), command))
                return new ProcessStartInfo(System.Reflection.Assembly.GetEntryAssembly().Location,
                    "--child " + command.ToString());
#endif
            return null;
        }

        // A known code page resolves ambiguous byte sequences. Otherwise prefer BOM,
        // then strict UTF-8, then the Windows OEM code page for a console-less child.
        private static string Decode(byte[] bytes, int? codePage)
        {
            if (bytes.Length >= 2 && bytes[0] == 255 && bytes[1] == 254)
                return new UnicodeEncoding(false, true, true).GetString(bytes, 2, bytes.Length - 2);
            if (bytes.Length >= 2 && bytes[0] == 254 && bytes[1] == 255)
                return new UnicodeEncoding(true, true, true).GetString(bytes, 2, bytes.Length - 2);
            if (bytes.Length >= 3 && bytes[0] == 239 && bytes[1] == 187 && bytes[2] == 191)
                return new UTF8Encoding(false, true).GetString(bytes, 3, bytes.Length - 3);
            if (!codePage.HasValue)
            {
                try { return new UTF8Encoding(false, true).GetString(bytes); }
                catch (DecoderFallbackException) { codePage = (int)GetOEMCP(); }
            }
            return Encoding.GetEncoding(codePage.Value, EncoderFallback.ExceptionFallback,
                DecoderFallback.ExceptionFallback).GetString(bytes);
        }

        // Keep draining oversized output to EOF so the child cannot block on a full pipe.
        private static Task<byte[]> Drain(Stream stream)
        {
            return Task.Factory.StartNew(delegate
            {
                using (MemoryStream output = new MemoryStream())
                {
                    byte[] block = new byte[8192];
                    bool overflow = false;
                    int read;
                    while ((read = stream.Read(block, 0, block.Length)) != 0)
                    {
                        if (output.Length + read > Limit) overflow = true;
                        if (!overflow) output.Write(block, 0, read);
                    }
                    return overflow ? null : output.ToArray();
                }
            }, System.Threading.CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        internal OperationResult<ProcessOutput> Run(ReadOnlyCommand command, int timeoutMs, int? codePage = null)
        {
            if (command == ReadOnlyCommand.BatteryXml || command == ReadOnlyCommand.SleepXml)
                return OperationResult<ProcessOutput>.Fail(ErrorCode.InvalidInput, Strings.Get("Error.UseReportApi"));
            if (command >= ReadOnlyCommand.ActiveScheme && command <= ReadOnlyCommand.Schemes && !codePage.HasValue)
                codePage = (int)GetOEMCP();
            return RunScoped(command, timeoutMs, codePage,
                (directory, output) => OperationResult<ProcessOutput>.Ok(output));
        }

        internal OperationResult<BatteryReport> CollectBatteryReport(IBatteryReportParser parser)
        {
            return Collect(ReadOnlyCommand.BatteryXml, parser);
        }

        internal OperationResult<ReadOnlyCollection<SleepSession>> CollectSleep(ISleepStudyParser parser)
        {
            return SleepReport(ReadOnlyCommand.SleepXml, parser);
        }

        // Framework StreamReader BOM detection may replace the supplied strict
        // decoder with a replacement-fallback encoding. Select it explicitly.
        private static StreamReader OpenReport(FileStream file)
        {
            int a = file.ReadByte(), b = file.ReadByte(), c = file.ReadByte(), d = file.ReadByte();
            Encoding encoding;
            if ((a == 255 && b == 254 && c == 0 && d == 0) || (a == 0 && b == 0 && c == 254 && d == 255))
                throw new InvalidDataException();
            if ((a == 255 && b == 254) || (a == 254 && b == 255))
            {
                encoding = new UnicodeEncoding(a == 254, false, true);
                file.Position = 2;
            }
            else
            {
                encoding = new UTF8Encoding(false, true);
                file.Position = a == 239 && b == 187 && c == 191 ? 3 : 0;
            }
            return new StreamReader(file, encoding, false);
        }

        private OperationResult<ReadOnlyCollection<SleepSession>> SleepReport(ReadOnlyCommand command, ISleepStudyParser parser)
        {
            return RunScoped(command, 60000, null, delegate(string directory, ProcessOutput ignored)
            {
                string path = Path.Combine(directory, "sleep.xml");
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException();
                using (FileStream file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None,
                    4096, FileOptions.DeleteOnClose | FileOptions.SequentialScan))
                {
                    if (file.Length > 32 * 1024 * 1024)
                        return OperationResult<ReadOnlyCollection<SleepSession>>.Fail(ErrorCode.OutputLimit, Strings.Get("Error.SleepReportTooLarge"));
                    using (TextReader reader = OpenReport(file))
                        return parser.Parse(reader);
                }
            });
        }

#if SELFTEST
        internal OperationResult<ReadOnlyCollection<SleepSession>> SleepFixture(bool broken, ISleepStudyParser parser)
        {
            return SleepReport(broken ? ReadOnlyCommand.BrokenSleep : ReadOnlyCommand.SleepFixture, parser);
        }

        internal OperationResult<BatteryReport> CollectFixture(bool broken, IBatteryReportParser parser)
        {
            return Collect(broken ? ReadOnlyCommand.BrokenReport : ReadOnlyCommand.ReportFixture, parser);
        }

        internal bool AcceptedBadEncoding(bool sleep)
        {
            return sleep ? SleepReport(ReadOnlyCommand.BadStudyBytes, new SleepStudyParser()).Success :
                Collect(ReadOnlyCommand.BadBatteryBytes, new BatteryReportParser()).Success;
        }
#endif

        private OperationResult<BatteryReport> Collect(ReadOnlyCommand command, IBatteryReportParser parser)
        {
            OperationResult<BatteryReport> result = RunScoped(command, 30000, null, delegate(string directory, ProcessOutput ignored)
            {
                string path = Path.Combine(directory, "battery.xml");
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    return OperationResult<BatteryReport>.Fail(ErrorCode.InvalidInput, Strings.Get("Error.InvalidReportFile"));
                using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None,
                    4096, FileOptions.DeleteOnClose | FileOptions.SequentialScan))
                {
                    if (stream.Length > 16 * 1024 * 1024)
                        return OperationResult<BatteryReport>.Fail(ErrorCode.OutputLimit, Strings.Get("Error.ReportTooLarge"));
                    using (TextReader reader = OpenReport(stream))
                        return parser.Parse(reader);
                }
            });
            if (result.Success) return result;
            string reason = result.Error == ErrorCode.Timeout ? Strings.Get("Error.BatteryTimeout") :
                result.Error == ErrorCode.InvalidInput ? Strings.Get("Error.BatteryInvalid") :
                result.Error == ErrorCode.OutputLimit ? Strings.Get("Error.BatteryTooLarge") : Strings.Get("Overview.ReportFailed");
            return OperationResult<BatteryReport>.Fail(result.Error, Redactor.SafeText(reason));
        }

        private OperationResult<T> RunScoped<T>(ReadOnlyCommand command, int timeoutMs, int? codePage,
            Func<string, ProcessOutput, OperationResult<T>> consume)
        {
            ProcessId = null;
            if (cancellation.IsCancellationRequested)
                return OperationResult<T>.Fail(ErrorCode.Cancelled, Strings.Get("Error.Cancelled"));
            ProcessStartInfo info = StartInfo(command);
            if (info == null || timeoutMs <= 0 || timeoutMs > 300000)
                return OperationResult<T>.Fail(ErrorCode.InvalidInput, Strings.Get("Error.InvalidCommand"));
            return RunScoped(info, timeoutMs, codePage, command == ReadOnlyCommand.BatteryXml ||
                command == ReadOnlyCommand.SleepXml, consume);
        }

#if !SELFTEST
        internal bool Backup(Guid scheme, string destination)
        {
            if (scheme == Guid.Empty) return false;
            ProcessStartInfo info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), "/export");
            return RunScoped(info, 15000, null, true, delegate(string directory, ProcessOutput ignored)
            {
                using (FileStream source = File.OpenRead(Path.Combine(directory, "scheme.pow")))
                {
                    if (source.Length == 0 || source.Length > 16777216) throw new InvalidDataException();
                    using (FileStream backup = ChangeStore.CreateProtected(destination, false))
                    {
                        source.CopyTo(backup);
                        backup.Flush(true);
                    }
                }
                return OperationResult<bool>.Ok(true);
            }, scheme).Success;
        }

        internal bool SetWake(string verifiedName, bool enable)
        {
            if (!DeviceInventory.SafeName(verifiedName)) return false;
            ProcessStartInfo info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"),
                (enable ? "/deviceenablewake \"" : "/devicedisablewake \"") + verifiedName + "\"");
            return RunScoped(info, 10000, null, true, (dir, output) => OperationResult<bool>.Ok(true)).Success;
        }
#endif

        private OperationResult<T> RunScoped<T>(ProcessStartInfo info, int timeoutMs, int? codePage, bool discardText,
            Func<string, ProcessOutput, OperationResult<T>> consume, Guid? export = null)
        {
            string scratch = Path.Combine(tempRoot, "PowerDesk-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(scratch);
                try
                {
                    if (info.Arguments == "/sleepstudy /xml /output")
                        info.Arguments += " \"" + Path.Combine(scratch, "sleep.xml") + "\"";
                    if (export.HasValue)
                        info.Arguments += " \"" + Path.Combine(scratch, "scheme.pow") + "\" " + export.Value.ToString("D");
                    info.UseShellExecute = false;
                    info.CreateNoWindow = true;
                    info.RedirectStandardOutput = true;
                    info.RedirectStandardError = true;
                    info.WorkingDirectory = scratch;
                    info.EnvironmentVariables["TEMP"] = scratch;
                    info.EnvironmentVariables["TMP"] = scratch;
                    OperationResult<ProcessOutput> capture = Capture(info, timeoutMs, codePage, discardText);
                    if (!capture.Success) return OperationResult<T>.Fail(capture.Error, capture.Message);
                    return consume(scratch, capture.Value);
                }
                finally { Directory.Delete(scratch, true); }
            }
            catch (Exception)
            {
                return OperationResult<T>.Fail(ErrorCode.ProcessFailed, Strings.Get("Error.RunnerFailed"));
            }
        }

        private OperationResult<ProcessOutput> Capture(ProcessStartInfo info, int timeoutMs, int? codePage, bool discardText)
        {
            using (Process child = Process.Start(info))
            {
                try
                {
                    ProcessId = child.Id;
                    Task<byte[]> stdout = Drain(child.StandardOutput.BaseStream);
                    Task<byte[]> stderr = Drain(child.StandardError.BaseStream);
                    Stopwatch elapsed = Stopwatch.StartNew();
                    bool exited = false;
                    while (!cancellation.IsCancellationRequested && elapsed.ElapsedMilliseconds < timeoutMs)
                    {
                        int remaining = Math.Max(1, timeoutMs - (int)elapsed.ElapsedMilliseconds);
                        if (child.WaitForExit(cancellation.CanBeCanceled ? Math.Min(remaining, 100) : remaining))
                        {
                            exited = true;
                            break;
                        }
                    }
                    if (!exited) Stop(child);
                    bool drained = Task.WaitAll(new Task[] { stdout, stderr }, 3000);
                    if (cancellation.IsCancellationRequested)
                        return OperationResult<ProcessOutput>.Fail(ErrorCode.Cancelled, Strings.Get("Error.Cancelled"));
                    if (!drained || !exited)
                        return OperationResult<ProcessOutput>.Fail(ErrorCode.Timeout, Strings.Get("Error.ProcessTimeout"));
                    if (child.ExitCode != 0)
                        return OperationResult<ProcessOutput>.Fail(ErrorCode.ProcessFailed, Strings.Format("Error.ProcessExitCode", child.ExitCode));
                    if (stdout.Result == null || stderr.Result == null)
                        return OperationResult<ProcessOutput>.Fail(ErrorCode.OutputLimit, Strings.Get("Error.ProcessOutputLimit"));
                    // powercfg prints the temporary path. Never decode or forward that diagnostic.
                    if (discardText) return OperationResult<ProcessOutput>.Ok(new ProcessOutput("", ""));
                    return OperationResult<ProcessOutput>.Ok(new ProcessOutput(Decode(stdout.Result, codePage),
                        Decode(stderr.Result, codePage)));
                }
                finally { if (!child.HasExited) Stop(child); }
            }
        }

        private static void Stop(Process child)
        {
            try { if (!child.HasExited) child.Kill(); }
            catch (InvalidOperationException) { if (!child.HasExited) throw; }
            if (!child.WaitForExit(3000)) throw new TimeoutException();
        }
    }
}
