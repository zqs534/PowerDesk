using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Threading;
using PowerDesk.Core;
using PowerDesk.Safety;

namespace PowerDesk.Interop
{
    internal sealed class WmiBatteryProbe
    {
        // The field names are from the ROOT\WMI provider schema, not Win32_Battery.
        // Omit ManufactureDate (invalid CIM dates on some drivers) and serial numbers.
        private const string Static = "SELECT Active, InstanceName, DeviceName, ManufactureName, Capabilities, DesignedCapacity FROM BatteryStaticData";
        private const string Full = "SELECT Active, InstanceName, FullChargedCapacity FROM BatteryFullChargedCapacity";
        private const string Status = "SELECT Active, InstanceName, RemainingCapacity, Charging, Discharging, ChargeRate, DischargeRate, Voltage FROM BatteryStatus";
        private const string Cycles = "SELECT Active, InstanceName, CycleCount FROM BatteryCycleCount";
        private const string Fallback = "SELECT Name, DesignCapacity, FullChargeCapacity, EstimatedChargeRemaining FROM Win32_Battery";

        internal sealed class Row : Dictionary<string, object>
        {
            internal Row() : base(StringComparer.OrdinalIgnoreCase) { }
            internal object Field(string key) { object value; return TryGetValue(key, out value) ? value : null; }

            internal long? Number(string key)
            {
                long value;
                return long.TryParse(Convert.ToString(Field(key), CultureInfo.InvariantCulture), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out value) && value >= 0 && value < int.MaxValue ? (long?)value : null;
            }

            internal string Label(string key)
            {
                string value = Field(key) as string;
                return string.IsNullOrWhiteSpace(value) ? null : Redactor.SafeText(value.Trim());
            }
        }

        private static List<Row> Query(string scope, string query)
        {
            List<Row> rows = new List<Row>();
            try
            {
                EnumerationOptions options = new EnumerationOptions
                {
                    ReturnImmediately = true, Rewindable = false, Timeout = TimeSpan.FromSeconds(4)
                };
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(scope, query, options))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    foreach (ManagementObject result in results)
                    using (result)
                    {
                        if (rows.Count == BatteryInfo.MaximumPacks) return new List<Row>();
                        Row row = new Row();
                        foreach (PropertyData property in result.Properties)
                        {
                            if (property.Value != null) row[property.Name] = property.Value;
                        }
                        rows.Add(row);
                    }
                }
            }
            catch (Exception) { /* A missing or denied class must not hide the others. */ }
            return rows;
        }

        internal OperationResult<BatteryInfo[]> Read(bool? hasBattery)
        {
            return Read(hasBattery, CancellationToken.None);
        }

        internal OperationResult<BatteryInfo[]> Read(bool? hasBattery, CancellationToken cancellation)
        {
            if (hasBattery == false) return OperationResult<BatteryInfo[]>.Ok(new BatteryInfo[0]);
            List<Row> rows = new List<Row>();
            foreach (string query in new[] { Static, Full, Status, Cycles })
            {
                cancellation.ThrowIfCancellationRequested();
                rows.AddRange(Query(@"root\wmi", query));
            }
            cancellation.ThrowIfCancellationRequested();
            BatteryInfo[] packs = Assemble(rows, new List<Row>());
            if (packs.Length == 0 || packs.Any(b => !b.RelativeCapacity &&
                (b.Name == null || !b.DesignCapacityMWh.HasValue || !b.FullChargeCapacityMWh.HasValue || !b.Percent.HasValue)))
                packs = Assemble(rows, Query(@"root\cimv2", Fallback));
            return packs.Length > 0 ? OperationResult<BatteryInfo[]>.Ok(packs) :
                OperationResult<BatteryInfo[]>.Fail(ErrorCode.Unavailable, Redactor.SafeText(Strings.Get("Error.WmiUnavailable")));
        }

        internal static BatteryInfo[] Assemble(IEnumerable<Row> rows, IList<Row> fallback)
        {
            SortedDictionary<string, Row> devices = new SortedDictionary<string, Row>(StringComparer.OrdinalIgnoreCase);
            foreach (Row row in rows)
            {
                string key = row.Field("InstanceName") as string;
                if (string.IsNullOrWhiteSpace(key) || object.Equals(row.Field("Active"), false)) continue;
                Row pack;
                if (!devices.TryGetValue(key, out pack)) devices.Add(key, pack = new Row());
                foreach (KeyValuePair<string, object> pair in row) pack[pair.Key] = pair.Value;
            }
            if (devices.Count > BatteryInfo.MaximumPacks || fallback.Count > BatteryInfo.MaximumPacks) return new BatteryInfo[0];
            List<BatteryInfo> packs = devices.Values.Select(Decode).ToList();
            if (packs.Count == 0) return fallback.Select(DecodeFallback).ToArray();
            if (packs.Count == 1 && fallback.Count == 1)
            {
                BatteryInfo pack = packs[0], extra = DecodeFallback(fallback[0]);
                if (!pack.CompatibleWith(extra)) return packs.ToArray();
                pack.Name = pack.Name ?? extra.Name;
                pack.Percent = pack.Percent ?? extra.Percent;
                if (!pack.RelativeCapacity)
                {
                    pack.DesignCapacityMWh = pack.DesignCapacityMWh ?? extra.DesignCapacityMWh;
                    pack.FullChargeCapacityMWh = pack.FullChargeCapacityMWh ?? extra.FullChargeCapacityMWh;
                }
            }
            return packs.ToArray();
        }

        private static long? Capacity(long? value) { return BatteryInfo.Valid(value) ? value : null; }

        private static BatteryInfo DecodeFallback(Row row)
        {
            long? percent = row.Number("EstimatedChargeRemaining");
            return new BatteryInfo
            {
                Name = row.Label("Name"),
                DesignCapacityMWh = Capacity(row.Number("DesignCapacity")),
                FullChargeCapacityMWh = Capacity(row.Number("FullChargeCapacity")),
                Percent = percent <= 100 ? (int?)percent : null
            };
        }

        private static BatteryInfo Decode(Row row)
        {
            // poclass.h BATTERY_CAPACITY_RELATIVE. Capabilities itself is unsigned and
            // may also include BATTERY_SYSTEM_BATTERY (the high bit).
            uint flags;
            bool known = uint.TryParse(Convert.ToString(row.Field("Capabilities"), CultureInfo.InvariantCulture), out flags);
            bool relative = known && (flags & 0x40000000u) != 0;
            long? full = Capacity(row.Number("FullChargedCapacity"));
            long? remaining = row.Number("RemainingCapacity");
            BatteryInfo info = new BatteryInfo
            {
                Name = row.Label("DeviceName"),
                Manufacturer = row.Label("ManufactureName"),
                CycleCount = BatteryInfo.ValidCycles(row.Number("CycleCount")),
                VoltageMV = (int?)Capacity(row.Number("Voltage")),
                RelativeCapacity = relative
            };
            if (full.HasValue && remaining.HasValue && remaining <= full)
                info.Percent = (int)Math.Round(100.0 * remaining.Value / full.Value);
            if (!known || relative) return info;
            info.DesignCapacityMWh = Capacity(row.Number("DesignedCapacity"));
            info.FullChargeCapacityMWh = full;
            bool? charging = row.Field("Charging") as bool?;
            bool? discharging = row.Field("Discharging") as bool?;
            int? charge = (int?)row.Number("ChargeRate");
            int? discharge = (int?)row.Number("DischargeRate");
            if (charging == true && discharging != true) info.PowerMW = charge;
            else if (discharging == true && charging != true) info.PowerMW = -discharge;
            else if (charging == false && discharging == false && charge == 0 && discharge == 0) info.PowerMW = 0;
            return info;
        }
    }
}
