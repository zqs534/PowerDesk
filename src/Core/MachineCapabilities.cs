using System;

namespace PowerDesk.Core
{
    public interface IMachineProbe
    {
        OperationResult<BatteryStatus> ReadBattery();
        OperationResult<bool> ReadModernStandby();
        OperationResult<bool> ReadAdministrator();
        OperationResult<PowerPlan> ReadActivePlan();
    }

    public sealed class MachineCapabilities
    {
        public BatteryStatus Battery { get; private set; }
        public bool? HasBattery { get { return Battery.IsPresent; } }
        public bool? SupportsModernStandby { get; private set; }
        public bool? IsAdministrator { get; private set; }
        public PowerPlan ActivePlan { get; private set; }

        public string MachineType
        {
            get { return !HasBattery.HasValue ? "Unknown" : (HasBattery.Value ? "Laptop" : "Desktop"); }
        }

        public string Privilege
        {
            get { return !IsAdministrator.HasValue ? "Unknown" : (IsAdministrator.Value ? "Admin" : "Standard"); }
        }

        private MachineCapabilities() { }

        internal static MachineCapabilities Pending()
        {
            return new MachineCapabilities { Battery = new BatteryStatus(null, null, null, null, null) };
        }

        public static MachineCapabilities Detect(IMachineProbe probe)
        {
            if (probe == null) throw new ArgumentNullException("probe");
            return new MachineCapabilities
            {
                Battery = Read(probe.ReadBattery, null) ?? new BatteryStatus(null, null, null, null, null),
                ActivePlan = Read(probe.ReadActivePlan, null),
                SupportsModernStandby = Flag(probe.ReadModernStandby),
                IsAdministrator = Flag(probe.ReadAdministrator)
            };
        }

        private static bool? Flag(Func<OperationResult<bool>> read)
        {
            OperationResult<bool> result = TryRead(read);
            return result.Success ? (bool?)result.Value : null;
        }

        private static T Read<T>(Func<OperationResult<T>> read, T fallback)
        {
            OperationResult<T> result = TryRead(read);
            return result.Success ? result.Value : fallback;
        }

        // Each independent device or token query can fail in a restricted session.
        private static OperationResult<T> TryRead<T>(Func<OperationResult<T>> read)
        {
            try { return read(); }
            catch (Exception) { return OperationResult<T>.Fail(ErrorCode.Unavailable, Strings.Get("Error.ProbeUnavailable")); }
        }
    }
}
