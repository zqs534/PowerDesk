using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace PowerDesk.Core
{
    public enum SnapshotState
    {
        Created, Locked, Executing, Applied, RollingBack, RolledBack, RecoveryRequired
    }

    // V1 admits exactly one diff: a change of the active scheme GUID.
    public sealed class DryRunPlan
    {
        public Guid SnapshotId { get; private set; }
        public Guid Before { get; private set; }
        public Guid After { get; private set; }
        public string Fingerprint { get; private set; }

        internal DryRunPlan(SnapshotMetadata snapshot, Guid after)
        {
            SnapshotId = snapshot.Id;
            Before = snapshot.OriginalPlan;
            After = after;
            Fingerprint = Digest(string.Join("|", "active-plan-v1", SnapshotId.ToString("N"),
                snapshot.CreatedUtc.Ticks.ToString(CultureInfo.InvariantCulture), Before.ToString("N"), After.ToString("N")));
        }

        internal static string Digest(string text)
        {
            using (SHA256 hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "");
        }
    }

    public sealed class SnapshotMetadata
    {
        public Guid Id { get; private set; }
        public DateTime CreatedUtc { get; private set; }
        public SnapshotState State { get; private set; }
        public Guid OriginalPlan { get; private set; }
        public DryRunPlan LockedPlan { get; private set; }

        internal SnapshotMetadata(Guid id, DateTime created, Guid original, SnapshotState state, Guid? target)
        {
            Id = id;
            CreatedUtc = created;
            OriginalPlan = original;
            State = state;
            if (target.HasValue) LockedPlan = new DryRunPlan(this, target.Value);
        }

        internal SnapshotMetadata Transition(SnapshotState state, DryRunPlan plan)
        {
            return new SnapshotMetadata(Id, CreatedUtc, OriginalPlan, state, plan.After);
        }
    }
}
