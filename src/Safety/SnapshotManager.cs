using System;
using System.IO;
using System.Xml;
using PowerDesk.Core;

namespace PowerDesk.Safety
{
    // The v1 scheme switch exists only in the regression harness.
#if SELFTEST
    internal interface ISchemeTarget
    {
        Guid ReadActive();
        bool TryChange(Guid expected, Guid desired);
    }

    internal interface IRollback : IRollback<DryRunPlan, SnapshotMetadata> { }

    internal sealed partial class SnapshotManager : IRollback
    {
        private readonly SnapshotCatalog catalog;
        private readonly ISchemeTarget target;

        internal SnapshotManager(string directory, ISchemeTarget target)
        {
            if (target == null) throw new ArgumentNullException("target");
            catalog = new SnapshotCatalog(directory);
            this.target = target;
        }

        private OperationResult<T> Guard<T>(Func<OperationResult<T>> action)
        {
            try { using (catalog.Acquire()) return action(); }
            catch (Exception ex)
            {
                if (ex is InvalidDataException || ex is XmlException || ex is FormatException ||
                    ex is OverflowException || ex is ArgumentException)
                    return OperationResult<T>.Fail(ErrorCode.Integrity, Strings.Get("Error.CatalogCorrupt"));
                return OperationResult<T>.Fail(ErrorCode.Storage, Strings.Get("Error.CatalogAccess"));
            }
        }

        internal OperationResult<SnapshotMetadata[]> List()
        {
            return Guard(() => OperationResult<SnapshotMetadata[]>.Ok(catalog.List()));
        }

        internal OperationResult<SnapshotMetadata> Get(Guid id)
        {
            return Guard(() => OperationResult<SnapshotMetadata>.Ok(catalog.Load(id)));
        }

        internal OperationResult<SnapshotMetadata> Create()
        {
            return Guard(delegate
            {
                Guid before = target.ReadActive();
                if (before == Guid.Empty) return Reject(ErrorCode.Unavailable);
                return OperationResult<SnapshotMetadata>.Ok(catalog.Save(
                    new SnapshotMetadata(Guid.NewGuid(), DateTime.UtcNow, before, SnapshotState.Created, null)));
            });
        }

        internal OperationResult<DryRunPlan> Preview(Guid id, Guid after)
        {
            return Guard(delegate
            {
                SnapshotMetadata item = catalog.Load(id);
                if (item.State != SnapshotState.Created)
                    return OperationResult<DryRunPlan>.Fail(ErrorCode.InvalidState, Strings.Get("Error.SnapshotLocked"));
                if (after == Guid.Empty || after == item.OriginalPlan)
                    return OperationResult<DryRunPlan>.Fail(ErrorCode.InvalidInput, Strings.Get("Error.SnapshotTargetInvalid"));
                if (target.ReadActive() != item.OriginalPlan)
                    return OperationResult<DryRunPlan>.Fail(ErrorCode.Conflict, Strings.Get("Error.SnapshotPlanChanged"));
                return OperationResult<DryRunPlan>.Ok(new DryRunPlan(item, after));
            });
        }

        internal OperationResult<SnapshotMetadata> Lock(DryRunPlan reviewed)
        {
            if (reviewed == null) return Reject(ErrorCode.InvalidInput);
            return Guard(delegate
            {
                SnapshotMetadata item = catalog.Load(reviewed.SnapshotId);
                if (item.State != SnapshotState.Created) return Reject(ErrorCode.InvalidState);
                if (reviewed.After == Guid.Empty || reviewed.After == item.OriginalPlan ||
                    reviewed.Fingerprint != new DryRunPlan(item, reviewed.After).Fingerprint)
                    return Reject(ErrorCode.Integrity);
                if (target.ReadActive() != item.OriginalPlan) return Reject(ErrorCode.Conflict);
                return OperationResult<SnapshotMetadata>.Ok(catalog.Save(item.Transition(SnapshotState.Locked, reviewed)));
            });
        }

        internal OperationResult<SnapshotMetadata> Execute(DryRunPlan locked)
        {
            return Change(locked, false);
        }

        public OperationResult<SnapshotMetadata> Rollback(DryRunPlan locked)
        {
            return Change(locked, true);
        }

        private static bool NeedsRecovery(SnapshotState state)
        {
            return state == SnapshotState.Executing || state == SnapshotState.RollingBack ||
                state == SnapshotState.RecoveryRequired;
        }

        private OperationResult<SnapshotMetadata> Change(DryRunPlan approved, bool rollback)
        {
            if (approved == null) return Reject(ErrorCode.InvalidInput);
            return Guard(delegate
            {
                SnapshotMetadata item = catalog.Load(approved.SnapshotId);
                bool interrupted = NeedsRecovery(item.State);
                if (rollback ? item.State != SnapshotState.Applied && !interrupted : item.State != SnapshotState.Locked)
                    return Reject(ErrorCode.InvalidState);
                DryRunPlan plan = item.LockedPlan;
                if (plan == null || plan.Fingerprint != approved.Fingerprint) return Reject(ErrorCode.Integrity);
                // All snapshots here describe the same active scheme. A different snapshot
                // must never bypass an unresolved write, even after a process restart.
                if (!interrupted)
                {
                    foreach (SnapshotMetadata other in catalog.List())
                        if (NeedsRecovery(other.State)) return Reject(ErrorCode.RecoveryRequired);
                }
                Guid expected = rollback ? plan.After : plan.Before;
                Guid desired = rollback ? plan.Before : plan.After;
                Guid current = target.ReadActive();
                // A crash may have occurred on either side of the actual change.
                bool alreadyRestored = rollback && interrupted && current == desired;
                if (!alreadyRestored && current != expected) return Reject(ErrorCode.Conflict);

                SnapshotState pending = rollback ? SnapshotState.RollingBack : SnapshotState.Executing;
                catalog.Save(item.Transition(pending, plan));
                try
                {
                    if ((alreadyRestored || target.TryChange(expected, desired)) && target.ReadActive() == desired)
                    {
                        SnapshotState done = rollback ? SnapshotState.RolledBack : SnapshotState.Applied;
                        return OperationResult<SnapshotMetadata>.Ok(catalog.Save(item.Transition(done, plan)));
                    }
                }
                catch (Exception) { /* Uncertain write. Only a verified rollback can leave recovery. */ }
                try { catalog.Save(item.Transition(SnapshotState.RecoveryRequired, plan)); }
                catch (IOException) { /* The durable pending state also allows rollback only. */ }
                catch (UnauthorizedAccessException) { }
                return Reject(ErrorCode.RecoveryRequired);
            });
        }

        private static OperationResult<SnapshotMetadata> Reject(ErrorCode reason)
        {
            return OperationResult<SnapshotMetadata>.Fail(reason, reason == ErrorCode.RecoveryRequired
                ? Strings.Get("Error.SnapshotUnconfirmed") : Strings.Get("Error.SnapshotRejected"));
        }
    }
#endif
}
