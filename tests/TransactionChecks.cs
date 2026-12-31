using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using PowerDesk.Core;
using PowerDesk.Elevation;
using PowerDesk.Interop;
using PowerDesk.Safety;

namespace PowerDesk.Tests
{
    internal static partial class Program
    {
        private sealed class FakePower : IPlanChangeTarget
        {
            internal readonly ChangeStore Store;
            internal readonly string Root;
            internal PowerDiff Diff;
            internal Guid Scheme = Original;
            internal uint Current, Effective;
            internal bool ActivationFailure;
            internal int Writes, Confirms;
            internal bool LoseAck, Ignore, Missing, Deny, Drift, NoBackup;
            internal readonly List<SnapshotState> Observed = new List<SnapshotState>();

            internal FakePower(bool device, string existingRoot = null)
            {
                Root = existingRoot ?? Folder();
                Store = ChangeStore.Fixture(Root);
                Effective = Current = device ? 1u : 100u;
                Diff = new PowerDiff(Scheme, device ? null : Preset.All[0], Current,
                    device ? DeviceInventory.Key("USB Keyboard") : null);
            }

            public Guid ReadActive() { return Scheme; }
            public IEnumerable<PowerDiff> Candidates(bool device)
            {
                if (Diff.Device == device && !Missing) yield return Diff;
            }
            public uint? Read(PowerDiff diff, out string name)
            {
                name = diff.Device ? "USB Keyboard" : null;
                return Missing ? (uint?)null : Current;
            }
            public bool Export(Guid scheme, string path)
            {
                Require(Scheme == scheme && path.StartsWith(Store.Private, StringComparison.Ordinal), "backup path");
                if (!NoBackup) File.WriteAllText(path, "fixture-pow-" + scheme);
                return true;
            }
            public bool CompareAndWrite(PowerDiff diff, uint expected, uint desired)
            {
                ChangeRecord pending = Store.List().Single(r => r.State == SnapshotState.Executing ||
                    r.State == SnapshotState.RollingBack);
                Observed.Add(pending.State);
                Require(pending.BackupHash == Store.Hash(pending.Id) && pending.Diff.Fingerprint == diff.Fingerprint &&
                    (pending.State == SnapshotState.Executing || pending.State == SnapshotState.RollingBack), "pending");
                if (expected != Current || diff.Plan != Scheme) return false;
                ++Writes;
                if (!Ignore) Current = desired;
                if (!diff.Device && ActivationFailure) return false;
                Effective = Current;
                if (LoseAck) throw new IOException();
                return true;
            }
            public bool ReactivateOriginal(PowerDiff diff)
            {
                ChangeRecord pending = Store.List().Single(r => r.State == SnapshotState.RollingBack);
                Store.VerifyIntent(pending, true);
                Store.VerifyIntent(pending, false);
                if (diff.Device || pending.Diff.Fingerprint != diff.Fingerprint || Scheme != diff.Plan ||
                    Current != diff.Before || ActivationFailure) return false;
                Effective = Current;
                return true;
            }
            internal SnapshotManager Open()
            {
                return new SnapshotManager(Store, this, delegate(ChangeRecord item, string name, bool rollback)
                {
                    ++Confirms;
                    Require(Store.Load(item.Id).State == item.State && Store.Hash(item.Id) == item.BackupHash, "not persisted");
                    Observed.Add(item.State);
                    if (Drift) Current = 61;
                    return !Deny;
                });
            }
            internal OperationResult<ChangeRecord> Apply()
            {
                return Open().Run(Guid.NewGuid(), Diff.Fingerprint, Diff.Device, false);
            }
        }

        private static void CheckTransactions()
        {
            Check("2C: unprivileged cross-process SleepStudy channel, typed response and no UAC", delegate
            {
                var result = ElevationBroker.Simulate(ElevationAction.SleepStudy, delegate(Guid nonce, ElevationAction action)
                {
                    var info = new ProcessStartInfo(typeof(Program).Assembly.Location, "--fixture-reply " + nonce.ToString("N"))
                        { UseShellExecute = false, CreateNoWindow = true };
                    using (Process child = Process.Start(info))
                    {
                        if (child.WaitForExit(8000)) return child.ExitCode;
                        child.Kill(); child.WaitForExit(3000);
                        return -1;
                    }
                });
                Require(Value(result).Sessions[0].Offenders[0].ActivePercent == 15, "channel");
            });
            Check("2C: missing, mismatched or failed mapped report response rejected", delegate
            {
                var payload = new ReportChannel { Requests = new PowerRequest[0] };
                Require(ElevationBroker.Simulate(ElevationAction.Requests, (n, a) => 0).Error == ErrorCode.Integrity &&
                    ElevationBroker.Simulate(ElevationAction.Requests, (n, a) =>
                        ElevationBroker.SimulateReply(n, a, payload, true)).Error == ErrorCode.Integrity &&
                    !ElevationBroker.Simulate(ElevationAction.Requests, (n, a) => 13).Success, "bad reply");
            });
            Check("2C: normal user catalog rejected by shipping ACL check; test binary contains no real writer", delegate
            {
                Require(!ChangeStore.AcceptsDirectory(Folder()), "normal folder trusted");
                Require(typeof(Program).Assembly.GetType("PowerDesk.Interop.WindowsPowerPlanTarget") == null &&
                    typeof(ProcessRunner).GetMethod("SetWake", System.Reflection.BindingFlags.NonPublic |
                        System.Reflection.BindingFlags.Instance) == null, "writer included");
            });
            Check("2C: all broker verbs enforce canonical nonce, no extra path or free parameters", delegate
            {
                string id = "ada7c7dec5aa497baa93a2f45064e603";
                string[] names = { "probe-admin", "sleep-study", "requests", "apply-policy", "disable-wake", "rollback-policy", "restore-wake" };
                Guid parsed;
                Require(names.Length == Enum.GetValues(typeof(ElevationAction)).Length, "uncovered action");
                foreach (string name in names)
                {
                    Require(ElevationBroker.TryValidate(new[] { "--elevated", name, id }, out parsed), "valid");
                    foreach (string arg in new[] { id.ToUpperInvariant(), id + " ", "../x", "c:\\a", id + "\" /requestsoverride",
                        id + "&echo", Guid.Empty.ToString("N") })
                        Require(!ElevationBroker.TryValidate(new[] { "--elevated", name, arg }, out parsed), "nonce");
                    Require(!ElevationBroker.TryValidate(new[] { "--elevated", name, id, "device" }, out parsed) &&
                        !ElevationBroker.TryValidate(new[] { "--elevated", name + ".cmd", id }, out parsed), "injection");
                }
                Require(ElevationBroker.Exchange(ElevationAction.DisableWake, "free text").Error == ErrorCode.InvalidInput &&
                    ElevationBroker.Exchange(ElevationAction.Requests, id).Error == ErrorCode.InvalidInput, "metadata");
            });
            Check("2C: exact wake membership, duplicate, unplugged, missing query and unsafe device names", delegate
            {
                string[] names = { "USB Keyboard" };
                var devices = new DeviceInventory { Armed = names, All = names, Programmable = names };
                uint v;
                string key = DeviceInventory.Key(names[0]);
                Require(devices.Resolve(key, out v) == names[0] && v == 1, "enabled");
                devices.Armed = new string[0];
                Require(devices.Resolve(key, out v) == names[0] && v == 0, "disabled");
                devices.All = new[] { names[0], "usb keyboard" };
                Require(devices.Resolve(key, out v) == null, "ambiguous");
                devices.All = new string[0];
                Require(devices.Resolve(key, out v) == null, "unplugged");
                devices.All = names;
                devices.Armed = null;
                Require(devices.Resolve(key, out v) == null, "unknown");
                devices.Armed = new[] { "garbled output" };
                Require(devices.Resolve(key, out v) == null, "invalid response");
                foreach (string invalid in new[] { "-flag", "/x", "name\" /x", "a\nb", @"..\a", "C:\\name", " x", "x|y" })
                    Require(!DeviceInventory.SafeName(invalid), "unsafe");
            });
            Check("2C: one-use local Dry-Run lock, protected re-confirmation mandatory", delegate
            {
                FakePower p = new FakePower(false) { Deny = true };
                using (ReviewTicket ticket = new ReviewTicket(p.Diff, null))
                {
                    Require(ticket.Lock() == p.Diff.Fingerprint, "ticket mismatch");
                    bool refused = false;
                    try { ticket.Lock(); } catch (InvalidDataException) { refused = true; }
                    Require(refused, "ticket replay");
                }
                Require(p.Apply().Error == ErrorCode.Denied && p.Store.List().Single().State == SnapshotState.Created &&
                    p.Confirms == 1 && p.Writes == 0, "denied");
            });
            Check("2C: user-created rollback record, forged digest and cross-action substitution rejected", delegate
            {
                FakePower p = new FakePower(false);
                ChangeRecord forged = new ChangeRecord(Guid.NewGuid(), DateTime.UtcNow, p.Diff,
                    DryRunPlan.Digest("fake-pow"), SnapshotState.Applied);
                ChangeStore user = ChangeStore.Fixture(Folder());
                user.Save(forged.At(SnapshotState.Created));
                user.Save(forged);
                Require(!p.Open().Rollback(forged).Success &&
                    !p.Open().Run(Guid.NewGuid(), DryRunPlan.Digest("forged"), false, false).Success &&
                    !p.Open().Run(Guid.NewGuid(), p.Diff.Fingerprint, true, false).Success && p.Writes == 0 && p.Confirms == 0, "forged");
            });
            Check("2C: administrator recheck before and after consent, scheme drift and missing device", delegate
            {
                FakePower p = new FakePower(false) { Current = 78 };
                Require(p.Apply().Error == ErrorCode.Conflict && p.Confirms == 0, "drift");
                p.Current = 100; p.Drift = true;
                Require(p.Apply().Error == ErrorCode.Conflict && p.Confirms == 1 && p.Writes == 0, "late drift");
                p.Current = 100; p.Scheme = Other;
                Require(p.Apply().Error == ErrorCode.Conflict && p.Writes == 0, "scheme");
                FakePower device = new FakePower(true) { Missing = true };
                Require(!device.Apply().Success && device.Writes == 0, "device");
            });
            foreach (bool device in new[] { false, true })
            {
                Check("2C: " + (device ? "device" : "policy") + " durable backup, pending states, readback, rollback and replay", delegate
                {
                    FakePower p = new FakePower(device);
                    ChangeRecord applied = Value(p.Apply());
                    Require(applied.State == SnapshotState.Applied && applied.BackupHash == p.Store.Hash(applied.Id) &&
                        p.Current == p.Diff.After && p.Writes == 1, "application");
                    string xml = File.ReadAllText(Directory.GetFiles(p.Root, "*.xml").Single());
                    Require(device ? xml.Contains("wakeDeviceSha256") && !xml.Contains("Keyboard") :
                        xml.Contains(PolicySetting.Cpu.Group.ToString()) && xml.Contains(PolicySetting.Cpu.Setting.ToString()), "metadata");
                    Require(!p.Open().Run(applied.Id, p.Diff.Fingerprint, device, false).Success, "nonce reuse");
                    ChangeRecord done = Value(p.Open().Rollback(applied));
                    Require(done.State == SnapshotState.RolledBack && p.Current == p.Diff.Before && p.Writes == 2 &&
                        !p.Open().Rollback(applied).Success && p.Observed.SequenceEqual(new[] { SnapshotState.Created,
                            SnapshotState.Executing, SnapshotState.Applied, SnapshotState.RollingBack }), "rollback");
                });
                Check("2C: " + (device ? "device" : "policy") + " lost acknowledgement blocks new snapshots and double restore", delegate
                {
                    FakePower p = new FakePower(device) { LoseAck = true };
                    Require(p.Apply().Error == ErrorCode.RecoveryRequired, "expected recovery");
                    ChangeRecord interrupted = p.Store.List().Single();
                    Require(interrupted.Interrupted && p.Apply().Error == ErrorCode.RecoveryRequired &&
                        p.Store.List().Length == 1, "new snapshot bypass");
                    Require(p.Open().Rollback(interrupted).Error == ErrorCode.RecoveryRequired &&
                        p.Current == p.Diff.Before, "lost rollback");
                    p.LoseAck = false;
                    Require(Value(p.Open().Rollback(interrupted)).State == SnapshotState.RolledBack && p.Writes == 2, "replay");
                });
            }
            Check("2C: third value on interrupted recovery remains untouched and blocks new operations", delegate
            {
                FakePower p = new FakePower(false);
                ChangeRecord applied = Value(p.Apply());
                p.Current = 61;
                Require(p.Open().Rollback(applied).Error == ErrorCode.Conflict && p.Writes == 1, "third value");
                p.Store.Save(applied.At(SnapshotState.Executing));
                Require(p.Open().Rollback(applied).Error == ErrorCode.Conflict && p.Apply().Error == ErrorCode.RecoveryRequired &&
                    p.Current == 61 && p.Writes == 1, "barrier");
            });
            Check("2C: missing, modified .pow and corrupt locked metadata fail closed", delegate
            {
                FakePower p = new FakePower(false) { NoBackup = true };
                Require(!p.Apply().Success && p.Writes == 0, "missing backup");
                p.NoBackup = false;
                ChangeRecord applied = Value(p.Apply());
                File.AppendAllText(p.Store.Backup(applied.Id), "tamper");
                Require(!p.Open().Rollback(applied).Success && p.Writes == 1, "modified backup");
                File.WriteAllText(Directory.GetFiles(p.Store.Private, "*.xml").Single(), "<snapshot/>");
                Require(!p.Open().Rollback(applied).Success && !p.Apply().Success && p.Writes == 1, "modified catalog");
            });
            Check("2C: false success, fresh manager and interrupted no-write recovery", delegate
            {
                FakePower p = new FakePower(false) { Ignore = true };
                Require(p.Apply().Error == ErrorCode.RecoveryRequired, "no readback");
                Require(Value(p.Open().Rollback(p.Store.List().Single())).State == SnapshotState.RolledBack && p.Writes == 1, "rewrite");
            });
            Check("2C: FileShare.Read lock on public mirror never aborts authoritative Apply/Rollback", delegate
            {
                FakePower p = new FakePower(false);
                FileStream applyLock = null;
                ChangeRecord applied;
                try
                {
                    SnapshotManager lockedApply = new SnapshotManager(p.Store, p, (record, name, rollback) =>
                    {
                        string mirror = Path.Combine(p.Root, record.Id.ToString("N") + ".xml");
                        applyLock = new FileStream(mirror, FileMode.Open, FileAccess.Read, FileShare.Read);
                        return true;
                    });
                    applied = Value(lockedApply.Run(Guid.NewGuid(), p.Diff.Fingerprint, false, false));
                    Require(applied.State == SnapshotState.Applied && p.Current == p.Diff.After &&
                        p.Store.MirrorDegraded && p.Store.Load(applied.Id).State == SnapshotState.Applied, "public lock broke apply");
                }
                finally { if (applyLock != null) applyLock.Dispose(); }
                string publicXml = Path.Combine(p.Root, applied.Id.ToString("N") + ".xml");
                Require(File.Exists(publicXml), "public mirror missing");
                using (FileStream hold = new FileStream(publicXml, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    ChangeRecord rolled = Value(p.Open().Rollback(applied));
                    Require(rolled.State == SnapshotState.RolledBack && p.Current == p.Diff.Before &&
                        p.Store.MirrorDegraded && p.Store.Load(applied.Id).State == SnapshotState.RolledBack, "public lock broke rollback");
                }
                // After lock release, subsequent Apply + mirror sync recovers cleanly.
                ChangeRecord second = Value(p.Apply());
                Require(second.State == SnapshotState.Applied && !p.Store.MirrorDegraded, "mirror did not recover");
            });
            Check("2C: protected install directory check and duplicate plan detection", delegate
            {
                Require(!ChangeStore.IsProtectedLocation(Folder()), "user temp folder treated as protected");
                Require(ChangeStore.IsProtectedLocation(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)),
                    "Program Files not recognized as protected");
                Require(PowerInspection.HasDuplicatePlans(new[] { new PowerPlan(Original, "A"), new PowerPlan(Original, "A") }) &&
                    !PowerInspection.HasDuplicatePlans(new[] { new PowerPlan(Original, "A"), new PowerPlan(Other, "B") }), "duplicate plans");
            });
            Check("2C: SyncPublicMirrors heals degraded mirrors and VerifyCompletedMirror separates lag from tampering", delegate
            {
                FakePower p = new FakePower(false);
                ChangeRecord applied = Value(p.Apply());
                string publicXml = Path.Combine(p.Root, applied.Id.ToString("N") + ".xml");
                ChangeRecord rolled;
                using (FileStream hold = new FileStream(publicXml, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    rolled = Value(p.Open().Rollback(applied));
                    Require(p.Store.MirrorDegraded && rolled.State == SnapshotState.RolledBack &&
                        p.Store.ListPublic().Single().State == SnapshotState.Applied, "mirror should lag while locked");
                    var lagReply = new ReportChannel { Completed = applied.Id, MirrorDegraded = true };
                    Require(ElevationBroker.VerifyCompletedMirror(ElevationAction.RollbackPolicy, Guid.NewGuid(),
                        applied.Fingerprint, lagReply, () => p.Store.ListPublic()).Error == ErrorCode.Unavailable,
                        "degraded lag misreported");
                    var tampered = new ReportChannel { Completed = applied.Id, MirrorDegraded = false };
                    Require(ElevationBroker.VerifyCompletedMirror(ElevationAction.RollbackPolicy, Guid.NewGuid(),
                        new string('0', 64), tampered, () => p.Store.ListPublic()).Error == ErrorCode.Integrity,
                        "tampered digest accepted");
                }
                Require(p.Store.SyncPublicMirrors() && !p.Store.MirrorDegraded &&
                    p.Store.ListPublic().Single().State == SnapshotState.RolledBack, "mirror did not reconcile");
                var okReply = new ReportChannel { Completed = applied.Id, MirrorDegraded = false };
                Require(ElevationBroker.VerifyCompletedMirror(ElevationAction.RollbackPolicy, Guid.NewGuid(),
                    applied.Fingerprint, okReply, () => p.Store.ListPublic()).Success, "synced mirror rejected");
                var encoded = okReply.Encode(ElevationAction.RollbackPolicy);
                var decoded = ReportChannel.Decode(ElevationAction.RollbackPolicy, encoded);
                Require(decoded.Completed == applied.Id && !decoded.MirrorDegraded, "channel roundtrip");
            });
            Check("2C: v0.1.0 legacy snapshot layout migrates into Private and supports rollback and new writes", delegate
            {
                FakePower p = new FakePower(false);
                ChangeRecord applied = Value(p.Apply());
                string privateXml = Path.Combine(p.Store.Private, applied.Id.ToString("N") + ".xml");
                string marker = Path.Combine(p.Store.Private, ".journal.v2");
                File.Delete(privateXml);
                File.Delete(marker);
                Require(p.Store.List().Length == 0 && p.Store.ListPublic().Length == 1, "legacy fixture setup");
                ChangeRecord rolled = Value(p.Open().Rollback(applied));
                Require(rolled.State == SnapshotState.RolledBack && File.Exists(privateXml) &&
                    File.Exists(marker) && p.Current == p.Diff.Before, "legacy migration rollback");
                ChangeRecord next = Value(p.Apply());
                Require(next.State == SnapshotState.Applied && p.Current == p.Diff.After, "post-migration apply");
            });
            Check("2C: IsProtectedLocation enforces fixed local drive, ancestor ACLs, trailing slash and file ACL", delegate
            {
                string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                Require(ChangeStore.IsProtectedLocation(pf) && ChangeStore.IsProtectedLocation(pf + "\\"), "Program Files trailing slash");
                Require(!ChangeStore.IsProtectedLocation(Path.GetPathRoot(pf)), "bare drive root accepted");
                Require(!ChangeStore.IsProtectedLocation(@"\\localhost\c$\Program Files"), "UNC path accepted");
                Require(!ChangeStore.IsProtectedLocation(Folder()), "user-writable folder accepted");
                string tempExe = Path.Combine(Folder(), "sample.exe");
                File.WriteAllText(tempExe, "fixture");
                Require(!ChangeStore.IsProtectedExecutable(tempExe), "user-writable exe accepted");
                Require(ChangeStore.IsProtectedExecutable(Path.Combine(Environment.SystemDirectory, "cmd.exe")),
                    "system cmd.exe rejected");
            });
        }
    }
}
