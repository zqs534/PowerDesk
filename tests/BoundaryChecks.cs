using System;
using System.Diagnostics;
using System.IO;
using PowerDesk.Core;
using PowerDesk.Elevation;
using PowerDesk.Interop;

namespace PowerDesk.Tests
{
    internal static partial class Program
    {
        private static void CheckElevation()
        {
            Check("Elevation: strict action, count and nonce allowlist; no launcher on invalid input", delegate
            {
                string id = "ada7c7dec5aa497baa93a2f45064e603";
                Guid parsed;
                Require(ElevationBroker.TryValidate(new[] { "--elevated", "probe-admin", id }, out parsed) &&
                    parsed == Guid.Parse(id), "valid probe rejected");
                foreach (string[] invalid in new string[][]
                {
                    null, new string[0], new[] { "--elevated", "probe-admin" },
                    new[] { "--elevated", "probe-admin", id, "/extra" },
                    new[] { "--elevated", "probe-admin", Guid.Empty.ToString("N") },
                    new[] { "--elevated", "1", id }, new[] { "--elevated", "probe-admin & echo", id },
                    new[] { "--elevated", "probe-admin", id + "\n" },
                    new[] { "--elevated", "probe-admin", id + " | echo" },
                    new[] { "--elevated", "probe-admin", @"..\result.txt" },
                    new[] { "--elevated", "probe-admin", id + "\" /x" },
                    new[] { "--elevated", "probe-admin", null }, new[] { "--run", "probe-admin", id }
                })
                {
                    Require(!ElevationBroker.TryValidate(invalid, out parsed) &&
                        ElevationBroker.Handle(invalid) == 2, "unexpected argument accepted");
                }
                bool called = false;
                ElevationBroker broker = new ElevationBroker(Folder(), delegate { called = true; return 0; });
                Require(broker.Request((ElevationAction)999).Error == ErrorCode.InvalidInput && !called, "unknown action");
            });

            Check("Elevation: cross-process mapped result round trip without UAC", delegate
            {
                string directory = Folder();
                ElevationBroker broker = new ElevationBroker(directory, delegate(Guid nonce)
                {
                    Require(Directory.GetFiles(directory).Length == 1, "missing result file");
                    ProcessStartInfo info = new ProcessStartInfo
                    {
                        FileName = System.Reflection.Assembly.GetExecutingAssembly().Location,
                        Arguments = "--elevated probe-admin " + nonce.ToString("N"),
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using (Process child = Process.Start(info))
                    {
                        if (child.WaitForExit(8000)) return child.ExitCode;
                        child.Kill();
                        child.WaitForExit(3000);
                        return -1;
                    }
                });
                Require(Value(broker.Request(ElevationAction.ProbeAdmin)) &&
                    Directory.GetFiles(directory).Length == 0, "invalid result or file leak");
            });

            Check("Elevation: missing reply, failure and cancellation clean up", delegate
            {
                string directory = Folder();
                foreach (Func<Guid, int> fake in new Func<Guid, int>[] {
                    delegate { return 0; }, delegate { return 5; }, delegate { throw new OperationCanceledException(); }
                })
                {
                    ElevationBroker broker = new ElevationBroker(directory, fake);
                    Require(broker.Request(ElevationAction.ProbeAdmin).Error == ErrorCode.Denied &&
                        Directory.GetFiles(directory).Length == 0, "failed transport did not close");
                }
            });

            Check("Elevation: 3-minute ticket window aligns with wait timeout and tolerates small NTP skew", delegate
            {
                long now = DateTime.UtcNow.Ticks;
                Require(ElevationBroker.IsTicketValid(now + TimeSpan.FromMinutes(3).Ticks, now), "3m ticket rejected");
                Require(ElevationBroker.IsTicketValid(now + TimeSpan.FromMinutes(3).Ticks + TimeSpan.FromSeconds(15).Ticks, now),
                    "minor clock skew rejected");
                Require(!ElevationBroker.IsTicketValid(now - 1, now), "expired ticket accepted");
                Require(!ElevationBroker.IsTicketValid(now + TimeSpan.FromMinutes(5).Ticks, now), "far-future ticket accepted");
            });
        }

        private static void CheckProcesses()
        {
            Check("Process: Chinese CP936 and English OEM CP437, both pipes", delegate
            {
                string directory = Folder();
                ProcessRunner runner = new ProcessRunner(directory);
                ProcessOutput cn = Value(runner.Run(ReadOnlyCommand.EchoChinese, 8000, 936));
                ProcessOutput en = Value(runner.Run(ReadOnlyCommand.EchoEnglish, 8000, 437));
                Require(cn.StandardOutput == "电源计划" && cn.StandardError == "电池" &&
                    en.StandardOutput == "Power scheme: café" && en.StandardError == "No errors", "console encoding");
                Require(Directory.GetFileSystemEntries(directory).Length == 0, "temporary file leak");
            });

            Check("Process: automatic UTF-8 and UTF-16 BOM detection", delegate
            {
                ProcessRunner runner = new ProcessRunner(Folder());
                Require(Value(runner.Run(ReadOnlyCommand.EchoUtf8, 8000)).StandardOutput == "节能 Battery" &&
                    Value(runner.Run(ReadOnlyCommand.EchoUtf16, 8000, 936)).StandardOutput == "平衡 Balanced", "unicode");
            });

            Check("Process: simultaneous drain and per-stream size cap", delegate
            {
                ProcessRunner runner = new ProcessRunner(Folder());
                ProcessOutput flood = Value(runner.Run(ReadOnlyCommand.Flood, 8000));
                Require(flood.StandardOutput.Length == 262144 && flood.StandardError.Length == 262144, "truncated");
                Require(runner.Run(ReadOnlyCommand.Overflow, 8000).Error == ErrorCode.OutputLimit, "unbounded output");
            });

            Check("Process: timeout terminates child and removes scratch directory", delegate
            {
                string directory = Folder();
                ProcessRunner runner = new ProcessRunner(directory);
                Stopwatch elapsed = Stopwatch.StartNew();
                OperationResult<ProcessOutput> result = runner.Run(ReadOnlyCommand.Sleep, 800);
                Require(result.Error == ErrorCode.Timeout && runner.ProcessId.HasValue && elapsed.ElapsedMilliseconds < 10000,
                    "not terminated within deadline: " + result.Error);
                bool alive;
                try
                {
                    using (Process child = Process.GetProcessById(runner.ProcessId.Value)) alive = !child.HasExited;
                }
                catch (ArgumentException) { alive = false; }
                Require(!alive && Directory.GetFileSystemEntries(directory).Length == 0, "orphan process or scratch files");
            });

            Check("Process: unknown command, invalid timeout and child failure", delegate
            {
                string directory = Folder();
                ProcessRunner runner = new ProcessRunner(directory);
                Require(runner.Run((ReadOnlyCommand)999, 100).Error == ErrorCode.InvalidInput &&
                    runner.Run(ReadOnlyCommand.ActiveScheme, 0).Error == ErrorCode.InvalidInput &&
                    !runner.ProcessId.HasValue, "invalid command started");
                Require(runner.Run(ReadOnlyCommand.Fail, 8000).Error == ErrorCode.ProcessFailed &&
                    Directory.GetFileSystemEntries(directory).Length == 0, "exit code or cleanup");
            });
        }
    }
}
