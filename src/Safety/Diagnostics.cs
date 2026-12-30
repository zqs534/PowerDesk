using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using PowerDesk.Core;

namespace PowerDesk.Safety
{
    internal sealed class Diagnostics
    {
        internal BatteryInfo[] Batteries { get; set; }
        internal SleepSession[] Sessions { get; set; }
        internal PowerRequest[] Requests { get; set; }
        internal WakeHistory Wake { get; set; }
        internal string[] Armed { get; set; }
        internal PowerEvent[] Events { get; set; }

        private static string SafeType(string type)
        {
            string[] known = { "Sleep", "Modern Standby", "Connected Standby", "ConnectedStandby", "S3",
                "Screen Off", "Hibernate", "睡眠", "现代待机", "Device", "Driver", "Processor", "Activator",
                "Process", "Service", "Networking", "设备", "驱动程序", "进程", "服务", "处理器" };
            return known.FirstOrDefault(n => n.Equals(type, StringComparison.OrdinalIgnoreCase)) ?? "Unknown";
        }

        private static string Stamp(DateTimeOffset? value)
        {
            return value.HasValue ? value.Value.ToString("o", CultureInfo.InvariantCulture) : null;
        }
        private static double? Seconds(TimeSpan? time)
        {
            return time.HasValue ? (double?)time.Value.TotalSeconds : null;
        }

        // All labels are constants, closed enums or report-local aliases.
        // There is deliberately no field for raw reasons, paths, SSIDs or device names.
        private static string Cell(object value, bool json, Redactor redactor, bool checkIdentity)
        {
            if (value == null) return json ? "null" : "未知";
            if (value is string)
            {
                string label = (string)value;
                if (label.IndexOfAny("\"\\|\r\n".ToCharArray()) >= 0) throw new InvalidDataException();
                if (redactor.RedactStructural(label) != label) throw new InvalidDataException();
                if (checkIdentity && redactor.Redact(label) != label) throw new InvalidDataException();
                return json ? "\"" + label + "\"" : label;
            }
            if (value is double && (double.IsNaN((double)value) || double.IsInfinity((double)value)))
                return json ? "null" : "未知";
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        private static string Table(bool json, string key, string title, string fields, IEnumerable<object[]> rows,
            Redactor redactor, bool checkIdentity = false)
        {
            string[] names = fields.Split(' ');
            if (json) return "\"" + key + "\":" + (rows == null ? "null" :
                "[" + string.Join(",", rows.Select(row => "{" + string.Join(",", names.Select((n, i) =>
                    "\"" + n + "\":" + Cell(row[i], true, redactor, checkIdentity))) + "}")) + "]");
            string heading = "## " + title + "\n\n";
            if (rows == null) return heading + "未采集或不可用\n";
            string[] lines = rows.Select(row => "| " + string.Join(" | ", row.Select(v => Cell(v, false, redactor, checkIdentity))) + " |").ToArray();
            if (lines.Length == 0) return heading + "无记录\n";
            return heading + "| " + string.Join(" | ", names) + " |\n|" + string.Concat(names.Select(n => " --- |")) +
                "\n" + string.Join("\n", lines) + "\n";
        }

        internal string Render(bool json, Redactor redactor)
        {
            if (redactor == null) throw new ArgumentNullException("redactor");
            Dictionary<string, int> aliases = new Dictionary<string, int>(StringComparer.Ordinal);
            Func<string, string> alias = name =>
            {
                if (string.IsNullOrEmpty(name)) return null;
                if (!aliases.ContainsKey(name)) aliases.Add(name, aliases.Count + 1);
                return "Source-" + aliases[name].ToString(CultureInfo.InvariantCulture);
            };
            string[] parts =
            {
                Table(json, "batteries", "电池健康", "id healthPct fullMWh designMWh cycles",
                    Batteries == null ? null : Batteries.Select((b, i) => new object[] { i + 1, b.HealthPercent,
                        b.RelativeCapacity ? null : b.FullChargeCapacityMWh, b.RelativeCapacity ? null : b.DesignCapacityMWh, b.CycleCount }), redactor),
                Table(json, "sessions", "睡眠会话（负值为掉电）", "id type start end seconds deltaMWh deltaPct dripsPct",
                    Sessions == null ? null : Sessions.Select((s, i) => new object[] { i + 1, SafeType(s.Type),
                        Stamp(s.Start), Stamp(s.End), Seconds(s.Duration), s.EnergyChangeMWh, s.EnergyChangePercent, s.DripsPercent }), redactor),
                Table(json, "offenders", "活跃来源", "session source type activeSeconds activePct",
                    Sessions == null ? null : Sessions.SelectMany((s, i) => s.Offenders.Select(o =>
                        new object[] { i + 1, alias(o.Name), SafeType(o.Type), Seconds(o.ActiveTime), o.ActivePercent })), redactor),
                Table(json, "requests", "防睡请求", "kind ownerType source", Requests == null ? null :
                    Requests.Select(p => new object[] { p.Kind.ToString(), p.OwnerKind.ToString(), alias(p.Owner) }), redactor),
                Table(json, "lastWake", "唤醒历史", "historyCount sourceCount", Wake == null ? null :
                    new[] { new object[] { Wake.Count, Wake.SourceCount } }, redactor),
                Table(json, "armed", "已启用唤醒的设备", "device", Armed == null ? null : Armed.Select(n => new object[] { alias(n) }), redactor),
                Table(json, "events", "系统电源事件", "time eventId", Events == null ? null :
                    Events.Select(e => new object[] { Stamp(e.Time), e.Id }), redactor)
            };
            string report = json ? "{\n" + string.Join(",\n", parts) + "\n}\n" :
                "# PowerDesk 脱敏诊断\n\n来源编号仅在本报告内有效。时间含时区，时长以秒计。\n\n" + string.Join("\n", parts);
            // Verify structural patterns (paths, UNC, env vars, 8.3 names, SSIDs) across the full document.
            // Schema keys and closed constants never depend on user/host names and must not fail on short identities.
            if (redactor.RedactStructural(report) != report) throw new InvalidDataException();
            return report;
        }

        internal void Export(string path, bool json)
        {
            if (string.IsNullOrWhiteSpace(path) || !string.Equals(Path.GetExtension(path),
                json ? ".json" : ".md", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
            string text = Render(json, Redactor.ForCurrentUser());
            string temp = Path.Combine(Path.GetDirectoryName(path), Guid.NewGuid().ToString("N") + ".tmp");
            bool created = false;
            try
            {
                using (FileStream file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    byte[] bytes = new UTF8Encoding(false).GetBytes(text);
                    file.Write(bytes, 0, bytes.Length);
                    file.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (created && File.Exists(temp)) File.Delete(temp); }
        }
    }
}

