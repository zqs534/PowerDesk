using System;
using System.IO;
using PowerDesk.Core;
using PowerDesk.Safety;

namespace PowerDesk.Tests
{
    internal static partial class Program
    {
        private static readonly Guid Original = new Guid("11111111-1111-4111-8111-111111111111");
        private static readonly Guid Desired = new Guid("22222222-2222-4222-8222-222222222222");
        private static readonly Guid Other = new Guid("33333333-3333-4333-8333-333333333333");

        private sealed class LocalPlan : ISchemeTarget
        {
            private readonly string file;
            internal readonly string DirectoryPath = Folder();
            internal int Writes;
            internal bool ThrowAfterWrite;
            internal bool SkipWrite;

            internal LocalPlan()
            {
                file = Path.Combine(DirectoryPath, "active.txt");
                Set(Original);
            }

            internal void Set(Guid plan) { File.WriteAllText(file, plan.ToString("N")); }
            public Guid ReadActive() { return Guid.ParseExact(File.ReadAllText(file), "N"); }
            public bool TryChange(Guid expected, Guid desired)
            {
                if (ReadActive() != expected) return false;
                ++Writes;
                if (!SkipWrite) Set(desired);
                if (ThrowAfterWrite) throw new IOException();
                return true;
            }

            internal SnapshotManager Open() { return new SnapshotManager(DirectoryPath, this); }

            internal DryRunPlan Locked()
            {
                SnapshotManager manager = Open();
                DryRunPlan diff = Value(manager.Preview(Value(manager.Create()).Id, Desired));
                Value(manager.Lock(diff));
                return diff;
            }
        }

        private static void CheckSnapshots()
        {
            Check("Snapshot: preview is read-only, unlocked execution and early rollback blocked", delegate
            {
                LocalPlan target = new LocalPlan();
                SnapshotManager manager = target.Open();
                SnapshotMetadata created = Value(manager.Create());
                Require(created.State == SnapshotState.Created && created.OriginalPlan == Original &&
                    created.LockedPlan == null && created.CreatedUtc.Kind == DateTimeKind.Utc, "bad capture");
                Require(!manager.Preview(created.Id, Original).Success && !manager.Preview(created.Id, Guid.Empty).Success,
                    "empty change");
                DryRunPlan plan = Value(manager.Preview(created.Id, Desired));
                Require(manager.Execute(plan).Error == ErrorCode.InvalidState && !manager.Rollback(plan).Success &&
                    target.Writes == 0 && Value(manager.Get(created.Id)).State == SnapshotState.Created, "unlocked mutation");
            });

            Check("Snapshot: persist locked diff, reopen, apply once and roll back once", delegate
            {
                LocalPlan target = new LocalPlan();
                DryRunPlan plan = target.Locked();
                SnapshotManager manager = target.Open();
                SnapshotMetadata[] listing = Value(manager.List());
                Require(listing.Length == 1 && listing[0].State == SnapshotState.Locked &&
                    listing[0].LockedPlan.Fingerprint == plan.Fingerprint, "lock not durable");
                Require(!manager.Lock(plan).Success && !manager.Rollback(plan).Success, "lock replay");
                Require(Value(manager.Execute(plan)).State == SnapshotState.Applied &&
                    target.ReadActive() == Desired && !manager.Execute(plan).Success, "apply or replay");
                IRollback recovery = target.Open();
                Require(Value(recovery.Rollback(listing[0].LockedPlan)).State == SnapshotState.RolledBack &&
                    target.ReadActive() == Original && !manager.Rollback(plan).Success &&
                    !manager.Execute(plan).Success && target.Writes == 2, "rollback or replay");
            });

            Check("Snapshot: substituted diff and live plan drift refused", delegate
            {
                LocalPlan target = new LocalPlan();
                SnapshotManager manager = target.Open();
                Guid id = Value(manager.Create()).Id;
                DryRunPlan plan = Value(manager.Preview(id, Desired));
                DryRunPlan wrong = Value(manager.Preview(id, Other));
                target.Set(Other);
                Require(manager.Lock(plan).Error == ErrorCode.Conflict, "stale preview");
                target.Set(Original);
                Value(manager.Lock(plan));
                Require(manager.Execute(wrong).Error == ErrorCode.Integrity, "wrong locked plan");
                target.Set(Other);
                Require(manager.Execute(plan).Error == ErrorCode.Conflict && target.Writes == 0, "stale execution");
                target.Set(Original);
                Value(manager.Execute(plan));
                target.Set(Other);
                Require(manager.Rollback(plan).Error == ErrorCode.Conflict && target.ReadActive() == Other &&
                    target.Writes == 1, "rollback clobbered a later change");
            });

            Check("Snapshot: corrupt manifest and concurrent catalog access fail closed", delegate
            {
                LocalPlan target = new LocalPlan();
                DryRunPlan plan = target.Locked();
                SnapshotManager manager = target.Open();
                using (new SnapshotCatalog(target.DirectoryPath).Acquire())
                    Require(manager.Execute(plan).Error == ErrorCode.Storage, "lock ignored");
                string path = Directory.GetFiles(target.DirectoryPath, "*.xml")[0];
                string xml = File.ReadAllText(path);
                File.WriteAllText(path, xml.Replace(Desired.ToString("D"), Other.ToString("D")));
                Require(manager.Execute(plan).Error == ErrorCode.Integrity && !manager.List().Success,
                    "corrupt target accepted");
                File.WriteAllText(path, xml.Replace("Locked", "Applied"));
                Require(manager.Rollback(plan).Error == ErrorCode.Integrity, "state tamper accepted");
                File.WriteAllText(path, "<snapshot/>");
                Require(!manager.Get(plan.SnapshotId).Success && target.Writes == 0, "truncated manifest accepted");
            });

            Check("Snapshot: post-write error, failed rollback and verified recovery", delegate
            {
                LocalPlan target = new LocalPlan();
                DryRunPlan plan = target.Locked();
                SnapshotManager manager = target.Open();
                target.ThrowAfterWrite = true;
                Require(manager.Execute(plan).Error == ErrorCode.RecoveryRequired &&
                    Value(manager.Get(plan.SnapshotId)).State == SnapshotState.RecoveryRequired &&
                    target.ReadActive() == Desired && !manager.Execute(plan).Success, "unverified apply");
                Require(manager.Rollback(plan).Error == ErrorCode.RecoveryRequired &&
                    target.ReadActive() == Original, "unverified rollback");
                target.ThrowAfterWrite = false;
                Require(Value(target.Open().Rollback(plan)).State == SnapshotState.RolledBack &&
                    target.Writes == 2, "repeated a completed restore");
            });

            Check("Snapshot: unfinished operation blocks another locked plan", delegate
            {
                LocalPlan target = new LocalPlan { SkipWrite = true };
                DryRunPlan first = target.Locked();
                DryRunPlan second = target.Locked();
                SnapshotManager manager = target.Open();
                Require(manager.Execute(first).Error == ErrorCode.RecoveryRequired, "missing recovery");
                target.SkipWrite = false;
                Require(target.Open().Execute(second).Error == ErrorCode.RecoveryRequired &&
                    target.ReadActive() == Original && target.Writes == 1, "second snapshot bypass");
                Value(manager.Rollback(first));
                Value(manager.Execute(second));
                Value(manager.Rollback(second));
            });

            Check("Snapshot: false writer success and interrupted transition", delegate
            {
                LocalPlan target = new LocalPlan { SkipWrite = true };
                DryRunPlan plan = target.Locked();
                SnapshotManager manager = target.Open();
                Require(manager.Execute(plan).Error == ErrorCode.RecoveryRequired, "did not read back");
                Value(manager.Rollback(plan));
                DryRunPlan next = target.Locked();
                SnapshotMetadata item = Value(manager.Get(next.SnapshotId));
                new SnapshotCatalog(target.DirectoryPath).Save(item.Transition(SnapshotState.Executing, next));
                target.Set(Desired);
                target.SkipWrite = false;
                Require(!target.Open().Execute(next).Success &&
                    Value(target.Open().Rollback(next)).State == SnapshotState.RolledBack &&
                    target.ReadActive() == Original, "interruption recovery");
            });
        }
    }
}
