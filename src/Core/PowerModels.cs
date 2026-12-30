using System;
using System.Collections.ObjectModel;

namespace PowerDesk.Core
{
    public sealed class BatteryStatus
    {
        public bool? IsPresent { get; private set; }
        public bool? OnAc { get; private set; }
        public bool? IsCharging { get; private set; }
        public int? Percent { get; private set; }
        public TimeSpan? Remaining { get; private set; }

        public BatteryStatus(bool? present, bool? onAc, bool? charging, int? percent, TimeSpan? remaining)
        {
            IsPresent = present;
            OnAc = onAc;
            IsCharging = present == true ? charging : null;
            Percent = present == true && percent >= 0 && percent <= 100 ? percent : null;
            Remaining = present == true ? remaining : null;
        }
    }

    public sealed class PowerPlan
    {
        public Guid Id { get; private set; }
        public string Name { get; private set; }

        public PowerPlan(Guid id, string name)
        {
            Id = id;
            Name = name;
        }
    }

    public sealed class SleepSession
    {
        public DateTimeOffset? Start { get; set; }
        public DateTimeOffset? End { get; set; }
        public string Type { get; set; }
        public TimeSpan? Duration { get; set; }
        // Signed change, negative for discharge.
        public long? EnergyChangeMWh { get; set; }
        public double? EnergyChangePercent { get; set; }
        public double? DripsPercent { get; set; }
        public Collection<Offender> Offenders { get; private set; }
        public string WakeReason { get; set; }
        public SleepSession() { Offenders = new Collection<Offender>(); }
        public bool HighDrain
        {
            get { return Duration.HasValue && Duration.Value.TotalMinutes >= 10 &&
                EnergyChangePercent <= -Duration.Value.TotalHours; }
        }
        public bool LowDrips { get { return DripsPercent < 80; } }
    }

    public sealed class Offender
    {
        public string Name { get; set; }
        public string Type { get; set; }
        public TimeSpan? ActiveTime { get; set; }
        public double? ActivePercent { get; set; }
    }

    public sealed class PowerEvent
    {
        public int Id { get; set; }
        public DateTimeOffset Time { get; set; }
        public string Summary
        {
            get
            {
                switch (Id)
                {
                    case 1: return Strings.Get("Event.1");
                    case 42: return Strings.Get("Event.42");
                    case 107: return Strings.Get("Event.107");
                    case 506: return Strings.Get("Event.506");
                    case 507: return Strings.Get("Event.507");
                    default: return Strings.Get("Common.Unknown");
                }
            }
        }
    }

    public sealed class WakeHistory
    {
        public int Count { get; set; }
        public int? SourceCount { get; set; }
        public string[] Sources { get; set; }
    }

    public enum RequestKind { Unknown, Display, System, AwayMode, Execution, PerformanceBoost, ActiveLockScreen, LegacyKernelCaller }
    public enum RequestOwner { Unknown, Process, Driver, Service }

    public sealed class PowerRequest
    {
        public RequestKind Kind { get; set; }
        public RequestOwner OwnerKind { get; set; }
        public string Owner { get; set; }
        public string Reason { get; set; }
    }
}
