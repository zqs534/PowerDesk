using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PowerDesk.Core;

namespace PowerDesk.Safety
{
    internal interface IRollback<T, R> { OperationResult<R> Rollback(T approved); }

    internal interface IPlanChangeTarget
    {
        Guid ReadActive();
        IEnumerable<PowerDiff> Candidates(bool device);
        bool Export(Guid scheme, string destination);
        uint? Read(PowerDiff diff, out string name);
        bool CompareAndWrite(PowerDiff diff, uint expected, uint desired);
        bool ReactivateOriginal(PowerDiff diff);
    }

    internal sealed partial class SnapshotManager : IRollback<ChangeRecord, ChangeRecord>
    {
        private readonly ChangeStore store;
        private readonly IPlanChangeTarget power;
        private readonly Func<ChangeRecord, string, bool, bool> confirm;

        internal SnapshotManager(ChangeStore store, IPlanChangeTarget power, Func<ChangeRecord, string, bool, bool> confirm)
        {
            if (store == null || power == null || confirm == null) throw new ArgumentNullException();
            this.store = store; this.power = power; this.confirm = confirm;
        }

        private static OperationResult<ChangeRecord> Stop(ErrorCode error)
        {
            return OperationResult<ChangeRecord>.Fail(error, Redactor.SafeText(
                error == ErrorCode.RecoveryRequired ? Strings.Get("Error.TxRecovery") :
                error == ErrorCode.Conflict ? Strings.Get("Error.TxConflict") :
                error == ErrorCode.Denied ? Strings.Get("Error.TxDenied") : Strings.Get("Error.TxIntegrity")));
        }

        // The transport carries an opaque digest only. Rebuild all candidates from
        // the live system. The second, elevated confirmation is mandatory even for
        // a correctly guessed digest and a syntactically valid broker request.
        internal OperationResult<ChangeRecord> Run(Guid nonce, string digest, bool device, bool restore)
        {
            if (!PowerDiff.IsDigest(digest) || nonce == Guid.Empty) return Stop(ErrorCode.InvalidInput);
            try
            {
                using (store.Acquire())
                {
                    store.Consume(nonce);
                    store.MigrateLegacyRecords();
                    ChangeRecord[] records = store.List();
                    store.CheckIntents(records);
                    store.SyncPublicMirrors();
                    try
                    {
                        if (restore)
                        {
                            ChangeRecord selected = records.SingleOrDefault(r => r.Fingerprint == digest && r.Diff.Device == device);
                            if (selected == null || !selected.Restorable) return Stop(ErrorCode.InvalidState);
                            if (records.Any(r => r.Id != selected.Id && r.Interrupted)) return Stop(ErrorCode.RecoveryRequired);
                            if (records.TakeWhile(r => r.Id != selected.Id).Any(r => r.Restorable &&
                                SameIndex(r.Diff, selected.Diff))) return Stop(ErrorCode.Conflict);
                            return Restore(selected);
                        }
                        if (records.Any(r => r.Interrupted)) return Stop(ErrorCode.RecoveryRequired);
                        // A damaged rollback chain cannot be buried under a new snapshot.
                        foreach (ChangeRecord previous in records.Where(r => r.Restorable)) Verify(previous);
                        PowerDiff diff = power.Candidates(device).SingleOrDefault(c => c.Device == device && c.Fingerprint == digest);
                        string name;
                        if (diff == null || Live(diff, out name) != diff.Before) return Stop(ErrorCode.Conflict);
                        ChangeRecord prior = records.FirstOrDefault(r => r.Restorable && SameIndex(r.Diff, diff));
                        DateTime now = DateTime.UtcNow;
                        // Reverse-order rollback is defined by creation time. Never
                        // let a clock adjustment insert an operation below its parent.
                        if (prior != null && (prior.Diff.After != diff.Before || prior.Created >= now))
                            return Stop(ErrorCode.Conflict);
                        if (!power.Export(diff.Plan, store.Backup(nonce))) return Stop(ErrorCode.Storage);
                        ChangeRecord created = store.Save(new ChangeRecord(nonce, now, diff,
                            store.Hash(nonce), SnapshotState.Created));
                        if (Live(diff, out name) != diff.Before) return Stop(ErrorCode.Conflict);
                        if (!confirm(created, name, false)) return Stop(ErrorCode.Denied);
                        Verify(created);
                        if (Live(diff, out name) != diff.Before) return Stop(ErrorCode.Conflict);
                        ChangeRecord locked = store.Save(created.At(SnapshotState.Locked));
                        return CommitChange(locked, false, diff.Before);
                    }
                    finally
                    {
                        if (store.MirrorDegraded) store.SyncPublicMirrors();
                    }
                }
            }
            catch (Exception) { return Stop(ErrorCode.Integrity); }
        }

        internal static bool SameIndex(PowerDiff a, PowerDiff b)
        {
            return a.Device ? b.Device && a.DeviceKey == b.DeviceKey :
                !b.Device && a.Plan == b.Plan && a.Preset.Setting == b.Preset.Setting && a.Preset.Ac == b.Preset.Ac;
        }

        public OperationResult<ChangeRecord> Rollback(ChangeRecord approved)
        {
            return approved == null ? Stop(ErrorCode.InvalidInput) :
                Run(Guid.NewGuid(), approved.Fingerprint, approved.Diff.Device, true);
        }

        private uint? Live(PowerDiff diff, out string name)
        {
            name = null;
            if (power.ReadActive() != diff.Plan) return null;
            uint? value = power.Read(diff, out name);
            return power.ReadActive() == diff.Plan ? value : null;
        }

        private void Verify(ChangeRecord item)
        {
            ChangeRecord file = store.Load(item.Id);
            if (file.Fingerprint != item.Fingerprint || item.State != file.State ||
                store.Hash(item.Id) != item.BackupHash) throw new InvalidDataException();
        }

        private OperationResult<ChangeRecord> Restore(ChangeRecord record)
        {
            Verify(record);
            string name;
            uint? value = Live(record.Diff, out name);
            if (value != record.Diff.After && !(record.Interrupted && value == record.Diff.Before))
                return Stop(ErrorCode.Conflict);
            if (value == record.Diff.After) store.VerifyIntent(record, false);
            if (!confirm(record, name, true)) return Stop(ErrorCode.Denied);
            return CommitChange(record, true, value.Value);
        }

        private OperationResult<ChangeRecord> CommitChange(ChangeRecord item, bool rollback, uint reviewedValue)
        {
            Verify(item);
            if (rollback ? !item.Restorable : item.State != SnapshotState.Locked) return Stop(ErrorCode.InvalidState);
            PowerDiff diff = item.Diff;
            uint expected = rollback ? diff.After : diff.Before;
            uint desired = rollback ? diff.Before : diff.After;
            string name;
            uint? current = Live(diff, out name);
            if (current != reviewedValue) return Stop(ErrorCode.Conflict);
            bool restored = rollback && item.Interrupted && current == desired;
            if (current != expected && !restored) return Stop(ErrorCode.Conflict);
            if (rollback && !restored) store.VerifyIntent(item, false);

            ChangeRecord pending = store.Save(item.At(rollback ? SnapshotState.RollingBack : SnapshotState.Executing));
            try
            {
                Verify(pending);
                bool resuming = store.PersistIntent(pending, rollback);
                // The persisted index can be ahead of the effective scheme if
                // rollback stopped before PowerSetActiveScheme returned.
                bool complete = restored;
                if (!restored) complete = power.CompareAndWrite(diff, expected, desired);
                else if (resuming && !diff.Device)
                {
                    store.VerifyIntent(pending, false);
                    complete = power.ReactivateOriginal(diff);
                }
                if (complete && Live(diff, out name) == desired)
                {
                    Verify(pending);
                    store.VerifyIntent(pending, rollback);
                    return OperationResult<ChangeRecord>.Ok(store.Save(item.At(rollback ?
                        SnapshotState.RolledBack : SnapshotState.Applied)));
                }
            }
            catch (Exception) { /* Keep a durable recovery barrier even on a lost post-write acknowledgement. */ }
            try { Verify(pending); store.Save(pending.At(SnapshotState.RecoveryRequired)); }
            catch (Exception) { /* Pending already persisted. Never replace a changed record. */ }
            return Stop(ErrorCode.RecoveryRequired);
        }
    }
}
