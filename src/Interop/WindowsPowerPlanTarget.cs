#if !SELFTEST
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using PowerDesk.Core;
using PowerDesk.Safety;

namespace PowerDesk.Interop
{
    // Created by the elevated handler only. The GUI has no write entry point on this class.
    internal sealed class WindowsPowerPlanTarget : IPlanChangeTarget, IRollback<ChangeRecord, ChangeRecord>
    {
        private readonly ProcessRunner runner;
        private readonly SnapshotManager manager;

        internal WindowsPowerPlanTarget(ChangeStore store, Func<ChangeRecord, string, bool, bool> confirm)
        {
            runner = new ProcessRunner(store.Private);
            manager = new SnapshotManager(store, this, confirm);
        }

        [DllImport("powrprof.dll", ExactSpelling = true)]
        private static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid plan, ref Guid group, ref Guid setting, uint value);
        [DllImport("powrprof.dll", ExactSpelling = true)]
        private static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid plan, ref Guid group, ref Guid setting, uint value);
        [DllImport("powrprof.dll", ExactSpelling = true)]
        private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);

        internal OperationResult<ChangeRecord> Run(Guid nonce, string digest, bool device, bool rollback)
        {
            return manager.Run(nonce, digest, device, rollback);
        }

        public OperationResult<ChangeRecord> Rollback(ChangeRecord record) { return manager.Rollback(record); }

        public Guid ReadActive()
        {
            PowerPlan current = new WindowsPowerProbe().ReadActivePlan().Value;
            return current == null ? Guid.Empty : current.Id;
        }

        IEnumerable<PowerDiff> IPlanChangeTarget.Candidates(bool device) { return PowerInspection.Read(runner, true).Options(device); }

        bool IPlanChangeTarget.Export(Guid scheme, string destination)
        {
            return ReadActive() == scheme && runner.Backup(scheme, destination) && ReadActive() == scheme;
        }

        public uint? Read(PowerDiff diff, out string name)
        {
            name = null;
            if (!diff.Device) return PowerInspection.ReadIndex(diff.Plan, diff.Preset.Setting, diff.Preset.Ac);
            uint value;
            name = PowerInspection.Inventory(runner).Resolve(diff.DeviceKey, out value);
            return name == null ? (uint?)null : value;
        }

        bool IPlanChangeTarget.CompareAndWrite(PowerDiff diff, uint expected, uint desired)
        {
            string name;
            if (!((expected == diff.Before && desired == diff.After) || (expected == diff.After && desired == diff.Before)) ||
                Read(diff, out name) != expected || ReadActive() != diff.Plan) return false;
            if (diff.Device) return runner.SetWake(name, desired == 1);
            Guid plan = diff.Plan, group = diff.Preset.Setting.Group, setting = diff.Preset.Setting.Setting;
            uint error = diff.Preset.Ac ?
                PowerWriteACValueIndex(IntPtr.Zero, ref plan, ref group, ref setting, desired) :
                PowerWriteDCValueIndex(IntPtr.Zero, ref plan, ref group, ref setting, desired);
            return error == 0 && Activate(diff, desired);
        }

        bool IPlanChangeTarget.ReactivateOriginal(PowerDiff diff)
        {
            return !diff.Device && Activate(diff, diff.Before);
        }

        private bool Activate(PowerDiff diff, uint desired)
        {
            Guid plan = diff.Plan;
            string name;
            return Read(diff, out name) == desired && ReadActive() == plan &&
                PowerSetActiveScheme(IntPtr.Zero, ref plan) == 0;
        }
    }
}
#endif
