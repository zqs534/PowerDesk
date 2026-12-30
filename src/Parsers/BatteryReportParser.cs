using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using PowerDesk.Core;

namespace PowerDesk.Parsers
{
    public sealed class BatteryReportParser : IBatteryReportParser
    {
        private const string Schema = "http://schemas.microsoft.com/battery/2012";
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        public OperationResult<BatteryReport> Parse(TextReader report)
        {
            if (report == null) return Invalid();
            try
            {
                XElement root = ReportXml.Read(report, 8 * 1024 * 1024);
                XNamespace ns = root.Name.Namespace;
                if (root.Name.LocalName != "BatteryReport" || (ns != XNamespace.None && ns.NamespaceName != Schema))
                    return Invalid();

                XElement header = root.Element(ns + "ReportInformation");
                DateTimeOffset? scan = Stamp(Field(header, "ScanTime"), false);
                DateTimeOffset? local = Stamp(Field(header, "LocalScanTime"), true);
                BatteryReport result = new BatteryReport { GeneratedAt = scan ?? local };
                foreach (XElement node in Rows(root, "Batteries", "Battery"))
                {
                    if (result.Batteries.Count >= BatteryInfo.MaximumPacks) return Invalid();
                    bool relative = IsTrue(Field(node, "RelativeCapacity"));
                    BatteryInfo info = new BatteryInfo
                    {
                        Name = Field(node, "Id"), Manufacturer = Field(node, "Manufacturer"),
                        CycleCount = BatteryInfo.ValidCycles(Number(node, "CycleCount")),
                        RelativeCapacity = relative,
                        DesignCapacityMWh = relative ? null : Capacity(node, "DesignCapacity"),
                        FullChargeCapacityMWh = relative ? null : Capacity(node, "FullChargeCapacity")
                    };
                    if (relative || info.Name != null || info.Manufacturer != null || info.DesignCapacityMWh.HasValue ||
                        info.FullChargeCapacityMWh.HasValue || info.CycleCount.HasValue) result.Batteries.Add(info);
                }
                DateTimeOffset? anchor = local ?? scan;
                ReadHistory(root, result, anchor.HasValue ? (DateTime?)anchor.Value.Date : null);
                if (result.Batteries.Count == 0 && result.History.Count == 0 && result.Usage.Count == 0) return Invalid();
                return OperationResult<BatteryReport>.Ok(result);
            }
            catch (Exception) { return Invalid(); }
        }

        private static OperationResult<BatteryReport> Invalid()
        {
            // Never include XML, exception details, system identifiers or file names.
            return OperationResult<BatteryReport>.Fail(ErrorCode.InvalidInput, "电池报告不完整或格式不受支持");
        }

        private static IEnumerable<XElement> Rows(XElement root, string parent, string row)
        {
            XNamespace ns = root.Name.Namespace;
            return root.Elements(ns + parent).Elements(ns + row);
        }

        private static string Field(XElement node, string name)
        {
            if (node == null) return null;
            XElement child = node.Element(node.Name.Namespace + name);
            string raw = (string)node.Attribute(name) ?? (child == null || child.HasElements ? null : child.Value);
            return string.IsNullOrWhiteSpace(raw) || raw.Length > 128 ? null : raw.Trim();
        }

        private static bool IsTrue(string value)
        {
            return value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        }

        private static long? Number(XElement node, string key)
        {
            long value;
            return long.TryParse(Field(node, key), NumberStyles.None, Invariant, out value) &&
                value < int.MaxValue ? (long?)value : null;
        }

        private static long? Capacity(XElement node, string key)
        {
            long? value = Number(node, key);
            return BatteryInfo.Valid(value) ? value : null;
        }

        private static DateTimeOffset? Stamp(string raw, bool assumeLocal = false)
        {
            if (raw == null || raw.Length < 10 || raw[4] != '-' || raw[7] != '-') return null;
            DateTimeOffset stamp;
            return DateTimeOffset.TryParse(raw, Invariant,
                assumeLocal ? DateTimeStyles.AssumeLocal : DateTimeStyles.AssumeUniversal, out stamp)
                ? (DateTimeOffset?)stamp : null;
        }

        private static DateTime? LocalTime(XElement node, string key)
        {
            DateTimeOffset? stamp = Stamp(Field(node, "Local" + key), true) ?? Stamp(Field(node, key), false);
            return stamp.HasValue ? (DateTime?)stamp.Value.DateTime : null;
        }

        private static TimeSpan? Duration(string value)
        {
            if (value == null) return null;
            try
            {
                long ticks;
                TimeSpan span = long.TryParse(value, NumberStyles.None, Invariant, out ticks)
                    ? TimeSpan.FromTicks(ticks) : XmlConvert.ToTimeSpan(value);
                return span >= TimeSpan.Zero && span <= TimeSpan.FromHours(25) ? (TimeSpan?)span : null;
            }
            catch (FormatException) { return null; }
            catch (OverflowException) { return null; }
        }

        private static void ReadHistory(XElement root, BatteryReport result, DateTime? asOf)
        {
            bool physical = !result.Batteries.Any(b => b.RelativeCapacity);
            SortedDictionary<DateTime, CapacityPoint> points = new SortedDictionary<DateTime, CapacityPoint>();
            SortedDictionary<DateTime, DailyUsage> days = new SortedDictionary<DateTime, DailyUsage>();
            foreach (XElement entry in Rows(root, "History", "HistoryEntry"))
            {
                DateTime? from = LocalTime(entry, "StartDate"), to = LocalTime(entry, "EndDate");
                if (!from.HasValue || to < from) continue;
                DateTime date = from.Value.Date;
                long? full = Capacity(entry, "FullChargeCapacity");
                if (physical && full.HasValue)
                    points[date] = new CapacityPoint { Date = date, EndDate = to, FullChargeCapacityMWh = full.Value };
                // Weekly rows are valid capacity samples but not daily usage totals.
                if (to.HasValue && (to.Value - from.Value).TotalHours > 25) continue;
                TimeSpan? active = Duration(Field(entry, "ActiveDcTime"));
                long? energy = Number(entry, "ActiveDcEnergy"), standby = Number(entry, "CsDcEnergy");
                long? drain = !physical || (!energy.HasValue && !standby.HasValue)
                    ? (long?)null : energy.GetValueOrDefault() + standby.GetValueOrDefault();
                if (active.HasValue || drain.HasValue)
                    days[date] = new DailyUsage { Date = date, ActiveOnBattery = active, DischargeMWh = drain };
            }
            // RecentUsage covers partial days. Never add it to the corresponding History total.
            foreach (DailyUsage recent in RecentDays(root, physical))
            {
                DailyUsage day;
                if (!days.TryGetValue(recent.Date, out day)) days.Add(recent.Date, recent);
                else
                {
                    day.ActiveOnBattery = day.ActiveOnBattery ?? recent.ActiveOnBattery;
                    day.DischargeMWh = day.DischargeMWh ?? recent.DischargeMWh;
                }
            }
            DateTime end = asOf ?? points.Keys.Concat(days.Keys).DefaultIfEmpty(DateTime.MinValue).Max();
            foreach (CapacityPoint point in points.Values)
                if (point.Date <= end && (end - point.Date).Days < 30) result.History.Add(point);
            foreach (DailyUsage day in days.Values)
                if (day.Date <= end && (end - day.Date).Days < 30) result.Usage.Add(day);
        }

        private static IEnumerable<DailyUsage> RecentDays(XElement root, bool physical)
        {
            Dictionary<DateTime, DailyUsage> days = new Dictionary<DateTime, DailyUsage>();
            HashSet<DateTime> incompleteEnergy = new HashSet<DateTime>();
            foreach (XElement entry in Rows(root, "RecentUsage", "UsageEntry"))
            {
                string ac = Field(entry, "Ac"), type = Field(entry, "EntryType");
                if (ac != "0" && !string.Equals(ac, "false", StringComparison.OrdinalIgnoreCase)) continue;
                if (type != "Active" && type != "ConnectedStandby") continue;
                DateTime? stamp = LocalTime(entry, "Timestamp");
                if (!stamp.HasValue) continue;
                DateTime date = stamp.Value.Date;
                TimeSpan? span = Duration(Field(entry, "Duration"));
                long? drain = physical ? Number(entry, "Discharge") : null;
                if (!span.HasValue && !drain.HasValue) continue;
                TimeSpan remaining = span.GetValueOrDefault();
                TimeSpan untilMidnight = TimeSpan.FromDays(1) - stamp.Value.TimeOfDay;
                // Time can be split at midnight. A session-wide energy reading cannot
                // be reliably apportioned, so prefer History or leave that day unknown.
                bool split = remaining > untilMidnight;
                do
                {
                    DailyUsage day;
                    if (!days.TryGetValue(date, out day)) days.Add(date, day = new DailyUsage { Date = date });
                    TimeSpan slice = remaining < untilMidnight ? remaining : untilMidnight;
                    if (type == "Active" && span.HasValue)
                        day.ActiveOnBattery = day.ActiveOnBattery.GetValueOrDefault() + slice;
                    if (split || !drain.HasValue) incompleteEnergy.Add(date);
                    else day.DischargeMWh = day.DischargeMWh.GetValueOrDefault() + drain.Value;
                    remaining -= slice;
                    if (remaining > TimeSpan.Zero) date = date.AddDays(1);
                    untilMidnight = TimeSpan.FromDays(1);
                } while (remaining > TimeSpan.Zero);
            }
            foreach (DateTime date in incompleteEnergy) days[date].DischargeMWh = null;
            return days.Values;
        }
    }
}
