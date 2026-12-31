using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using PowerDesk.Core;

namespace PowerDesk.Parsers
{
    public sealed class SleepStudyParser : ISleepStudyParser
    {
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private const string Schema = "http://schemas.microsoft.com/sleepstudy/2012";

        public OperationResult<ReadOnlyCollection<SleepSession>> Parse(TextReader report)
        {
            try
            {
                XElement root = ReportXml.Read(report, 16 * 1024 * 1024);
                if (!Is(root, "SleepStudy", "SleepStudyReport") ||
                    (root.Name.Namespace != XNamespace.None && root.Name.NamespaceName != Schema))
                    throw new InvalidDataException();
                List<SleepSession> result = new List<SleepSession>();
                if (root.Elements().Any(n => Is(n, "Error", "Errors", "Failure"))) throw new InvalidDataException();
                bool relative = root.DescendantsAndSelf().Any(n => n.Name.Namespace == root.Name.Namespace &&
                    ((Is(n, "RelativeCapacity") && Flag(n.Value)) || Flag((string)n.Attribute("RelativeCapacity"))));
                foreach (XElement node in root.Descendants().Where(n => IsSession(n, root)))
                {
                    string type = Field(node, "Type", "SessionType", "ScenarioType", "State", "Name");
                    if (type != null && new[] { "Active", "ScreenOn", "Screen On", "Shutdown", "活动", "屏幕开启" }
                        .Contains(type, StringComparer.OrdinalIgnoreCase)) continue;
                    if (result.Count >= 4096) throw new InvalidDataException();
                    SleepSession item = new SleepSession
                    {
                        Type = type, Start = Stamp(node, "EntryTimestamp", "StartTimestamp", "StartTime", "Start",
                            "EntryLocalTimestamp", "LocalStartTimestamp", "EntryTimestampLocal", "StartTimestampLocal"),
                        End = Stamp(node, "ExitTimestamp", "EndTimestamp", "EndTime", "End",
                            "ExitLocalTimestamp", "LocalEndTimestamp", "ExitTimestampLocal", "EndTimestampLocal"),
                        Duration = Span(node, "Duration", "DurationInUs", "DurationSeconds", "DurationMs"),
                        DripsPercent = Percent(node, "DripsPercent", "DripsPercentage", "LowPowerStateTimePercent",
                            "LowPowerStatePercent", "SWDripsPercentage", "DRIPS")
                    };
                    if (item.Start.HasValue && item.End.HasValue)
                    {
                        if (item.End < item.Start) throw new InvalidDataException();
                        TimeSpan span = item.End.Value - item.Start.Value;
                        if (span > TimeSpan.FromDays(365))
                        {
                            item.End = null;
                            item.Duration = null;
                        }
                        else item.Duration = span;
                    }
                    else if (item.Duration.HasValue)
                    {
                        long margin = TimeSpan.FromDays(1).Ticks;
                        long deltaTicks = item.Duration.Value.Ticks;
                        if (item.Start.HasValue)
                        {
                            if (item.Start.Value.UtcTicks <= DateTimeOffset.MaxValue.Ticks - margin - deltaTicks)
                                item.End = item.Start.Value + item.Duration.Value;
                        }
                        else if (item.End.HasValue)
                        {
                            if (item.End.Value.UtcTicks >= margin + deltaTicks)
                                item.Start = item.End.Value - item.Duration.Value;
                        }
                    }
                    if (item.DripsPercent == null)
                        item.DripsPercent = Share(Span(node, "LowPowerStateTime", "DripsResidencyInUs", "SleepSwDripsResidencyInUs"), item.Duration);
                    long? start = Unsigned(node, "EntryRemainingCapacity", "StartChargeCapacity", "StartCapacity");
                    long? end = Unsigned(node, "ExitRemainingCapacity", "EndChargeCapacity", "EndCapacity");
                    long? full = Unsigned(node, "EntryFullCapacity", "EntryFullChargeCapacity", "StartFullChargeCapacity", "FullChargeCapacity");
                    long? delta = Number(node, "EnergyChangeMWh", "EnergyChange") ?? (end - start) ??
                        -Unsigned(node, "EnergyDrain", "Discharge", "EnergyDrained");
                    if (!Flag(Field(node, "BatteryCountChanged")))
                    {
                        item.EnergyChangePercent = SignedPercent(node, "EnergyChangePercent", "BatteryChangePercent", "EnergyChangePercentage");
                        if (!relative) item.EnergyChangeMWh = delta;
                        if (item.EnergyChangePercent == null && full > 0 && Math.Abs((double)(delta ?? 0)) <= full)
                            item.EnergyChangePercent = 100.0 * delta / full;
                    }
                    foreach (XElement top in node.Descendants().Where(n =>
                        (Is(n, "TopBlocker", "Offender", "TopOffender") ||
                        (Is(n, "Blocker", "Component", "Device", "Activator") && Is(n.Parent, "TopOffenders", "Offenders", "TopBlockers"))) &&
                        InScope(n, node)))
                    {
                        if (item.Offenders.Count >= 128) throw new InvalidDataException();
                        TimeSpan? active = Span(top, "ActiveTime", "ActiveTimeInUs", "ActiveDuration", "Duration", "ActiveTimeSeconds");
                        item.Offenders.Add(new Offender
                        {
                            Name = Field(top, "Name", "FriendlyName", "Id"), Type = Field(top, "Type", "Category"),
                            ActiveTime = active, ActivePercent = Percent(top, "ActiveTimePercent", "ActivePercent",
                                "ActiveTimePercentage", "ScenarioActiveTimePercent", "Percentage", "Percent") ?? Share(active, item.Duration)
                        });
                    }
                    result.Add(item);
                }
                return OperationResult<ReadOnlyCollection<SleepSession>>.Ok(result.OrderByDescending(s => s.Start).ToList().AsReadOnly());
            }
            catch (Exception)
            {
                return OperationResult<ReadOnlyCollection<SleepSession>>.Fail(ErrorCode.InvalidInput, "睡眠报告已损坏或格式不支持");
            }
        }

        private static bool Is(XElement node, params string[] names)
        {
            return node != null && names.Contains(node.Name.LocalName, StringComparer.OrdinalIgnoreCase);
        }

        // Only inspect the ancestors of candidate sessions and blockers. A nested
        // interval or foreign extension owns its own subtree.
        private static bool InScope(XElement node, XElement owner)
        {
            if (node.Name.Namespace != owner.Name.Namespace) return false;
            for (XElement parent = node.Parent; parent != null; parent = parent.Parent)
            {
                if (parent == owner) return true;
                if (parent.Name.Namespace != owner.Name.Namespace ||
                    Is(parent, "Session", "SleepSession", "ScenarioInstance", "OsStateInstance")) return false;
            }
            return false;
        }

        private static bool IsSession(XElement node, XElement root)
        {
            if (Is(node, "Session", "SleepSession"))
                return (node.Parent == root || Is(node.Parent, "Sessions", "SleepSessions")) && InScope(node, root);
            return Is(node, "ScenarioInstance", "OsStateInstance") && InScope(node, root);
        }

        private static bool Flag(string value)
        {
            return value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        }

        private static string Field(XElement node, params string[] names)
        {
            foreach (string name in names)
            {
                XAttribute a = node.Attributes().FirstOrDefault(x => x.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase));
                XElement e = a == null ? node.Elements().FirstOrDefault(x =>
                    x.Name.Namespace == node.Name.Namespace && Is(x, name) && !x.HasElements) : null;
                string value = a != null ? a.Value : e == null ? null : e.Value;
                if (!string.IsNullOrWhiteSpace(value) && value.Length <= 512) return value.Trim();
            }
            return null;
        }

        private static DateTimeOffset? Stamp(XElement node, params string[] keys)
        {
            long margin = TimeSpan.FromDays(1).Ticks;
            foreach (string key in keys)
            {
                DateTimeOffset stamp;
                string s = Field(node, key);
                if (s != null && s.Length >= 10 && DateTimeOffset.TryParse(s, Invariant,
                    DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeLocal, out stamp) &&
                    stamp.UtcTicks >= margin && stamp.UtcTicks <= DateTimeOffset.MaxValue.Ticks - margin)
                    return stamp;
            }
            return null;
        }

        private static long? Number(XElement node, params string[] keys)
        {
            foreach (string key in keys)
            {
                long v;
                if (long.TryParse(Field(node, key), NumberStyles.Integer, Invariant, out v) &&
                    v > -int.MaxValue && v < int.MaxValue) return v;
            }
            return null;
        }

        private static long? Unsigned(XElement node, params string[] keys)
        {
            foreach (string key in keys)
            {
                long? value = Number(node, key);
                if (value >= 0) return value;
            }
            return null;
        }

        private static double? SignedPercent(XElement node, params string[] keys)
        {
            foreach (string key in keys)
            {
                double v;
                string s = Field(node, key);
                if (s != null && double.TryParse(s.TrimEnd('%', '％'), NumberStyles.Float, Invariant, out v) &&
                    v >= -100 && v <= 100) return v;
            }
            return null;
        }

        private static double? Percent(XElement node, params string[] keys)
        {
            foreach (string key in keys)
            {
                double? value = SignedPercent(node, key);
                if (value >= 0) return value;
            }
            return null;
        }

        private static double? Share(TimeSpan? part, TimeSpan? total)
        {
            return total > TimeSpan.Zero && part <= total ? (double?)(100.0 * part.Value.Ticks / total.Value.Ticks) : null;
        }

        private static TimeSpan? Span(XElement node, params string[] keys)
        {
            foreach (string key in keys)
            {
                string value = Field(node, key);
                if (value == null) continue;
                TimeSpan time;
                double numeric;
                if (value.StartsWith("P", StringComparison.Ordinal))
                {
                    try { time = XmlConvert.ToTimeSpan(value); }
                    catch (FormatException) { continue; }
                    catch (OverflowException) { continue; }
                }
                else if (double.TryParse(value, NumberStyles.Float, Invariant, out numeric))
                {
                    double seconds = numeric / (key.EndsWith("InUs", StringComparison.Ordinal) ? 1000000 :
                        key.EndsWith("Ms", StringComparison.Ordinal) ? 1000 : 1);
                    if (!(seconds >= 0 && seconds <= 365 * 86400)) continue;
                    time = TimeSpan.FromTicks((long)Math.Round(seconds * TimeSpan.TicksPerSecond));
                }
                else if (!TimeSpan.TryParse(value, Invariant, out time)) continue;
                if (time >= TimeSpan.Zero && time.TotalDays <= 365) return time;
            }
            return null;
        }
    }
}
