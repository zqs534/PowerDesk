using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using PowerDesk.Core;
using PowerDesk.Parsers;

namespace PowerDesk.Interop
{
    internal sealed class DeviceInventory
    {
        internal string[] Armed, Programmable, All;

        internal static bool SafeName(string name)
        {
            return !string.IsNullOrWhiteSpace(name) && name.Length <= 256 && name.Trim() == name && !name.Contains("\uFFFD") &&
                name[0] != '-' && name[0] != '/' && !name.Any(char.IsControl) &&
                name.IndexOfAny("\"\\/<>|:*?%".ToCharArray()) < 0 &&
                name.All(c => !char.IsSurrogate(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format);
        }

        internal static string Key(string name) { return DryRunPlan.Digest("device-v1|" + name); }
        // Within one enumeration, retain the exact spelling and poison ambiguous
        // names, including duplicates that differ only in case. Never cache across
        // live reads: a device can be unplugged while a confirmation is visible.
        private static Dictionary<string, string> Unique(string[] names)
        {
            var table = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in names) table[name] = table.ContainsKey(name) ? null : name;
            return table;
        }

        internal IEnumerable<KeyValuePair<string, uint>> Eligible()
        {
            if (Armed == null || Programmable == null || All == null) yield break;
            var exact = new HashSet<string>(All, StringComparer.Ordinal);
            if (Armed.Any(n => !exact.Contains(n))) yield break;
            var all = Unique(All);
            var enabled = Unique(Armed);
            var writable = Unique(Programmable);
            foreach (string name in Programmable)
            {
                string found;
                if (!SafeName(name) || writable[name] == null || !all.TryGetValue(name, out found) || found != name) continue;
                bool armed = enabled.TryGetValue(name, out found);
                if (armed && found != name) continue;
                yield return new KeyValuePair<string, uint>(name, armed ? 1u : 0u);
            }
        }

        internal string Resolve(string key, out uint value)
        {
            value = uint.MaxValue;
            if (!PowerDiff.IsDigest(key)) return null;
            var device = Eligible().SingleOrDefault(pair => Key(pair.Key) == key);
            if (device.Key != null) value = device.Value;
            return device.Key;
        }
    }

    internal sealed class PowerInspection
    {
        internal PowerPlan Active;
        internal PowerPlan[] Plans;
        internal bool ListVerified;
        internal readonly Dictionary<PolicySetting, uint?[]> Values = new Dictionary<PolicySetting, uint?[]>();
        private readonly Dictionary<Guid, Dictionary<PolicySetting, uint?[]>> alternatives =
            new Dictionary<Guid, Dictionary<PolicySetting, uint?[]>>();
        internal PowerEvent[] Events;
        internal WakeHistory Wake;
        internal DeviceInventory Devices;
        internal bool? Modern;

        [DllImport("powrprof.dll", ExactSpelling = true)]
        private static extern uint PowerEnumerate(IntPtr root, IntPtr scheme, IntPtr group, uint accessor,
            uint index, out Guid buffer, ref uint size);
        [DllImport("powrprof.dll", ExactSpelling = true)]
        private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid plan, ref Guid group, ref Guid setting, out uint value);
        [DllImport("powrprof.dll", ExactSpelling = true)]
        private static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid plan, ref Guid group, ref Guid setting, out uint value);

        internal static uint? ReadIndex(Guid plan, PolicySetting policy, bool ac)
        {
            Guid group = policy.Group, setting = policy.Setting;
            uint value;
            uint error = ac ? PowerReadACValueIndex(IntPtr.Zero, ref plan, ref group, ref setting, out value) :
                PowerReadDCValueIndex(IntPtr.Zero, ref plan, ref group, ref setting, out value);
            return error == 0 && value <= policy.Maximum ? (uint?)value : null;
        }

        internal static bool HasDuplicatePlans(IEnumerable<PowerPlan> plans)
        {
            if (plans == null) return false;
            HashSet<Guid> seen = new HashSet<Guid>();
            foreach (PowerPlan plan in plans)
                if (plan == null || plan.Id == Guid.Empty || !seen.Add(plan.Id)) return true;
            return false;
        }

        internal static PowerPlan[] Enumerate()
        {
            List<PowerPlan> plans = new List<PowerPlan>();
            HashSet<Guid> seen = new HashSet<Guid>();
            for (uint i = 0; i < 1024; ++i)
            {
                // powrprof.h POWER_DATA_ACCESSOR, ACCESS_SCHEME = 16.
                uint size = 16;
                Guid id;
                uint code = PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 16, i, out id, ref size);
                if (code == 259) return plans.ToArray(); // ERROR_NO_MORE_ITEMS
                if (code != 0 || size != 16 || id == Guid.Empty || !seen.Add(id)) return null;
                IntPtr ptr = Marshal.AllocHGlobal(16);
                try
                {
                    Marshal.StructureToPtr(id, ptr, false);
                    plans.Add(new PowerPlan(id, WindowsPowerProbe.ReadName(ptr) ?? id.ToString("D")));
                }
                finally { Marshal.FreeHGlobal(ptr); }
            }
            return null;
        }

        private static PowerEvent[] ReadEvents()
        {
            const string query = "*[System[(Provider[@Name='Microsoft-Windows-Kernel-Power'] and " +
                "(EventID=42 or EventID=107 or EventID=506 or EventID=507)) or " +
                "(Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and EventID=1)]]";
            try
            {
                EventLogQuery filter = new EventLogQuery("System", PathType.LogName, query) { ReverseDirection = true };
                List<PowerEvent> result = new List<PowerEvent>();
                using (EventLogReader reader = new EventLogReader(filter))
                {
                    for (int i = 0; i < 256; ++i)
                    {
                        using (EventRecord record = reader.ReadEvent(TimeSpan.FromSeconds(2)))
                        {
                            if (record == null) break;
                            if (record.TimeCreated.HasValue)
                                result.Add(new PowerEvent { Time = record.TimeCreated.Value, Id = record.Id });
                        }
                    }
                }
                return result.ToArray();
            }
            catch (Exception) { return null; }
        }

        private static T Query<T>(ProcessRunner runner, ReadOnlyCommand command, Func<TextReader, OperationResult<T>> parse)
            where T : class
        {
            OperationResult<ProcessOutput> result = runner.Run(command, 8000);
            if (!result.Success || !string.IsNullOrWhiteSpace(result.Value.StandardError)) return null;
            using (StringReader text = new StringReader(result.Value.StandardOutput)) return parse(text).Value;
        }

        internal static DeviceInventory Inventory(ProcessRunner runner)
        {
            PowerRequestsParser parser = new PowerRequestsParser();
            return new DeviceInventory
            {
                Programmable = Query<string[]>(runner, ReadOnlyCommand.Programmable, parser.ParseDevices),
                All = Query<string[]>(runner, ReadOnlyCommand.AllDevices, parser.ParseDevices),
                Armed = Query<string[]>(runner, ReadOnlyCommand.Armed, parser.ParseDevices)
            };
        }

        internal uint?[] Indices(PowerPlan plan, PolicySetting key)
        {
            Dictionary<PolicySetting, uint?[]> table = Values;
            uint?[] pair;
            if (plan == null || ((Active == null || plan.Id != Active.Id) && !alternatives.TryGetValue(plan.Id, out table)))
                return new uint?[2];
            return table.TryGetValue(key, out pair) ? pair : new uint?[2];
        }

        private static void Fill(Guid plan, Dictionary<PolicySetting, uint?[]> table)
        {
            foreach (PolicySetting policy in PolicySetting.All)
                table.Add(policy, new[] { ReadIndex(plan, policy, true), ReadIndex(plan, policy, false) });
        }

        internal static bool ListMatches(PowerPlan active, PowerPlan[] plans, ProcessOutput list)
        {
            if (active == null || plans == null || list == null || !string.IsNullOrWhiteSpace(list.StandardError)) return false;
            using (StringReader reader = new StringReader(list.StandardOutput))
                return PowerSchemeParser.Matches(reader, active.Id, plans.Select(p => p.Id));
        }

        internal static PowerInspection Read(ProcessRunner runner, bool transaction = false)
        {
            PowerInspection view = new PowerInspection();
            WindowsPowerProbe probe = new WindowsPowerProbe();
            if (!transaction)
            {
                view.Events = ReadEvents();
                view.Wake = Query<WakeHistory>(runner, ReadOnlyCommand.LastWake, new PowerRequestsParser().ParseLastWake);
            }
            view.Devices = Inventory(runner);
            OperationResult<bool> modern = probe.ReadModernStandby();
            if (modern.Success) view.Modern = modern.Value;
            view.Active = probe.ReadActivePlan().Value;
            view.Plans = Enumerate();
            OperationResult<ProcessOutput> list = runner.Run(ReadOnlyCommand.Schemes, 8000);
            view.ListVerified = list.Success && ListMatches(view.Active, view.Plans, list.Value);
            if (view.Active != null) Fill(view.Active.Id, view.Values);
            if (!transaction && view.Plans != null)
                foreach (PowerPlan p in view.Plans)
                    if (p != null && (view.Active == null || p.Id != view.Active.Id) && !view.alternatives.ContainsKey(p.Id))
                    {
                        var other = new Dictionary<PolicySetting, uint?[]>();
                        Fill(p.Id, other);
                        view.alternatives.Add(p.Id, other);
                    }
            return view;
        }

        internal IEnumerable<PowerDiff> Options(bool device)
        {
            if (Active == null || !ListVerified) yield break;
            if (device)
            {
                if (Devices == null || Devices.Armed == null) yield break;
                foreach (var deviceState in Devices.Eligible())
                    if (deviceState.Value == 1)
                        yield return new PowerDiff(Active.Id, null, 1, DeviceInventory.Key(deviceState.Key));
                yield break;
            }
            foreach (Preset preset in Preset.All)
            {
                uint? current = Values[preset.Setting][preset.Ac ? 0 : 1];
                if (current.HasValue && current != preset.Value)
                    yield return new PowerDiff(Active.Id, preset, current.Value, null);
            }
        }
    }
}
