using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace PowerDesk.Core
{
    public sealed class BatteryReport
    {
        public DateTimeOffset? GeneratedAt { get; set; }
        public Collection<BatteryInfo> Batteries { get; private set; }
        public Collection<CapacityPoint> History { get; private set; }
        public Collection<DailyUsage> Usage { get; private set; }

        public BatteryReport()
        {
            Batteries = new Collection<BatteryInfo>();
            History = new Collection<CapacityPoint>();
            Usage = new Collection<DailyUsage>();
        }
    }

    public sealed class CapacityPoint
    {
        public DateTime Date { get; set; }
        public DateTime? EndDate { get; set; }
        public long FullChargeCapacityMWh { get; set; }
    }

    public sealed class DailyUsage
    {
        public DateTime Date { get; set; }
        public TimeSpan? ActiveOnBattery { get; set; }
        public long? DischargeMWh { get; set; }
    }

    public sealed class BatteryInfo
    {
        // Resource budget for one selector, not a Windows hardware limit.
        internal const int MaximumPacks = 256;
        public string Name { get; set; }
        public string Manufacturer { get; set; }
        public bool RelativeCapacity { get; set; }
        public long? DesignCapacityMWh { get; set; }
        public long? FullChargeCapacityMWh { get; set; }
        public int? CycleCount { get; set; }
        public int? VoltageMV { get; set; }
        public int? PowerMW { get; set; } // Positive for charging, negative for discharging.
        public int? Percent { get; set; }

        public double? HealthPercent
        {
            get
            {
                if (RelativeCapacity || !Valid(DesignCapacityMWh) || !Valid(FullChargeCapacityMWh)) return null;
                double ratio = (double)FullChargeCapacityMWh.Value / DesignCapacityMWh.Value;
                // Treat gross inconsistencies as missing. Limit the displayed health to 100%.
                return ratio > 2 ? (double?)null : Math.Min(100, Math.Round(100 * ratio, 1));
            }
        }

        internal static bool Valid(long? value) { return value > 0 && value < int.MaxValue; }

        internal static int? ValidCycles(long? value)
        {
            // Windows also returns zero for hardware without a counter.
            return Valid(value) ? (int?)value.Value : null;
        }

        internal bool CompatibleWith(BatteryInfo other)
        {
            return (string.IsNullOrEmpty(Name) || string.IsNullOrEmpty(other.Name) ||
                string.Equals(Name, other.Name, StringComparison.OrdinalIgnoreCase)) &&
                (string.IsNullOrEmpty(Manufacturer) || string.IsNullOrEmpty(other.Manufacturer) ||
                string.Equals(Manufacturer, other.Manufacturer, StringComparison.OrdinalIgnoreCase));
        }

        // Only supplement missing values when the same pack can be identified.
        internal static BatteryInfo[] Combine(bool? present, IList<BatteryInfo> live, BatteryReport report)
        {
            if (present == false) return new BatteryInfo[0];
            if (report == null || report.Batteries.Count == 0) return live.ToArray();
            if (live.Count == 0) return report.Batteries.ToArray();
            List<BatteryInfo> result = new List<BatteryInfo>();
            HashSet<BatteryInfo> matched = new HashSet<BatteryInfo>();
            foreach (BatteryInfo item in live)
            {
                BatteryInfo match = null;
                if (live.Count == 1 && report.Batteries.Count == 1) match = report.Batteries[0];
                else if (!string.IsNullOrEmpty(item.Name) && live.Count(b =>
                    string.Equals(b.Name, item.Name, StringComparison.OrdinalIgnoreCase)) == 1)
                {
                    BatteryInfo[] candidates = report.Batteries.Where(b =>
                        string.Equals(b.Name, item.Name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                    if (candidates.Length == 1) match = candidates[0];
                }

                if (match == null || !item.CompatibleWith(match)) { result.Add(item); continue; }
                matched.Add(match);
                BatteryInfo merged = (BatteryInfo)item.MemberwiseClone();
                merged.Name = item.Name ?? match.Name;
                merged.Manufacturer = item.Manufacturer ?? match.Manufacturer;
                merged.CycleCount = item.CycleCount ?? match.CycleCount;
                if (!item.RelativeCapacity && !match.RelativeCapacity)
                {
                    merged.DesignCapacityMWh = item.DesignCapacityMWh ?? match.DesignCapacityMWh;
                    merged.FullChargeCapacityMWh = item.FullChargeCapacityMWh ?? match.FullChargeCapacityMWh;
                }
                result.Add(merged);
            }
            // Only add report-only packs if all live identities were matched once.
            if (matched.Count == live.Count && report.Batteries.Count > live.Count)
                result.AddRange(report.Batteries.Where(b => !matched.Contains(b)));
            return result.ToArray();
        }
    }
}
