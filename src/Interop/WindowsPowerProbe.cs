using System;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using PowerDesk.Core;

namespace PowerDesk.Interop
{
    internal sealed class WindowsPowerProbe : IMachineProbe
    {
        // winbase.h SYSTEM_POWER_STATUS. Keep 255 (unknown) separate from the no-battery bit.
        [StructLayout(LayoutKind.Sequential)]
        private struct PowerStatus
        {
            public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
            public uint BatteryLifeTime, BatteryFullLifeTime;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BatteryReportingScale
        {
            public uint Granularity, Capacity;
        }

        // winnt.h SYSTEM_POWER_CAPABILITIES, SDK 10.0.26100, NTDDI_WINTHRESHOLD branch.
        // BOOLEAN is one byte. Older targets reserve the two bytes after DiskSpinDown.
        [StructLayout(LayoutKind.Sequential)]
        private struct PowerCapabilities
        {
            public byte PowerButtonPresent, SleepButtonPresent, LidPresent;
            public byte SystemS1, SystemS2, SystemS3, SystemS4, SystemS5;
            public byte HiberFilePresent, FullWake, VideoDimPresent, ApmPresent, UpsPresent;
            public byte ThermalControl, ProcessorThrottle, ProcessorMinThrottle, ProcessorMaxThrottle;
            public byte FastSystemS4, Hiberboot, WakeAlarmPresent, AoAc, DiskSpinDown;
            public byte HiberFileType, AoAcConnectivitySupported;
            public byte Spare0, Spare1, Spare2, Spare3, Spare4, Spare5;
            public byte SystemBatteriesPresent, BatteriesAreShortTerm;
            public BatteryReportingScale Scale0, Scale1, Scale2;
            public int AcOnLineWake, SoftLidWake, RtcWake, MinDeviceWakeState, DefaultLowLatencyWake;
        }

        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern bool GetSystemPowerStatus(out PowerStatus status);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern IntPtr LocalFree(IntPtr memory);

        [DllImport("powrprof.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool GetPwrCapabilities(out PowerCapabilities capabilities);

        [DllImport("powrprof.dll", ExactSpelling = true)]
        private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);

        [DllImport("powrprof.dll", ExactSpelling = true)]
        private static extern uint PowerReadFriendlyName(IntPtr root, IntPtr scheme, IntPtr subgroup,
            IntPtr setting, [Out] byte[] buffer, ref uint size);

        public OperationResult<BatteryStatus> ReadBattery()
        {
            PowerStatus status;
            if (!GetSystemPowerStatus(out status))
                return OperationResult<BatteryStatus>.Fail(ErrorCode.Unavailable, Strings.Get("Error.ReadBatteryStatus"));
            return OperationResult<BatteryStatus>.Ok(DecodeBattery(status.BatteryFlag, status.ACLineStatus,
                status.BatteryLifePercent, status.BatteryLifeTime));
        }

        internal static BatteryStatus DecodeBattery(byte flag, byte ac, byte percent, uint seconds)
        {
            bool? present = flag == 255 ? (bool?)null : (flag & 128) == 0;
            return new BatteryStatus(present, ac > 1 ? (bool?)null : ac == 1, (flag & 8) != 0,
                percent, seconds == uint.MaxValue ? (TimeSpan?)null : TimeSpan.FromSeconds(seconds));
        }

        public OperationResult<bool> ReadModernStandby()
        {
            PowerCapabilities caps;
            if (Environment.OSVersion.Version < new Version(6, 2) ||
                Marshal.SizeOf(typeof(PowerCapabilities)) != 76 || !GetPwrCapabilities(out caps))
                return OperationResult<bool>.Fail(ErrorCode.Unavailable, Strings.Get("Error.StandbyUnknown"));
            return OperationResult<bool>.Ok(caps.AoAc != 0);
        }

        public OperationResult<bool> ReadAdministrator()
        {
            using (WindowsIdentity token = WindowsIdentity.GetCurrent())
            {
                return OperationResult<bool>.Ok(new WindowsPrincipal(token)
                    .IsInRole(WindowsBuiltInRole.Administrator));
            }
        }

        public OperationResult<PowerPlan> ReadActivePlan()
        {
            IntPtr scheme;
            if (PowerGetActiveScheme(IntPtr.Zero, out scheme) != 0 || scheme == IntPtr.Zero)
                return OperationResult<PowerPlan>.Fail(ErrorCode.Unavailable, Strings.Get("Error.ReadActivePlan"));
            try
            {
                Guid id = (Guid)Marshal.PtrToStructure(scheme, typeof(Guid));
                return OperationResult<PowerPlan>.Ok(new PowerPlan(id, ReadName(scheme) ?? id.ToString("D")));
            }
            finally { LocalFree(scheme); }
        }

        internal static string ReadName(IntPtr scheme)
        {
            uint bytes = 0;
            if (PowerReadFriendlyName(IntPtr.Zero, scheme, IntPtr.Zero, IntPtr.Zero, null, ref bytes) != 0 ||
                bytes < 2 || bytes > 65536) return null;
            byte[] buffer = new byte[bytes];
            if (PowerReadFriendlyName(IntPtr.Zero, scheme, IntPtr.Zero, IntPtr.Zero, buffer, ref bytes) != 0 ||
                bytes > buffer.Length || bytes % 2 != 0) return null;
            string name = Encoding.Unicode.GetString(buffer, 0, (int)bytes).TrimEnd((char)0).Trim();
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
    }
}
