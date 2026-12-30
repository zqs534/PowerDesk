using System;
using System.Globalization;

namespace PowerDesk.Core
{
    // GUIDs from winnt.h (10.0.26100) and powercfg /qh for USB selective suspend.
    internal sealed class PolicySetting
    {
        internal readonly string Name;
        internal readonly Guid Group, Setting;
        internal readonly uint Maximum;
        internal readonly string[] Labels;

        private PolicySetting(string name, string group, string setting, uint maximum, params string[] labels)
        {
            Name = name;
            Group = new Guid(group);
            Setting = new Guid(setting);
            Maximum = maximum;
            Labels = labels;
        }

        internal static readonly PolicySetting Lid = new PolicySetting("合盖动作",
            "4f971e89-eebd-4455-a8de-9e59040e7347", "5ca83367-6e45-459f-a27b-476b1d01c936", 3,
            "无操作", "睡眠", "休眠", "关机");
        internal static readonly PolicySetting Cpu = new PolicySetting("最大处理器状态",
            "54533251-82be-4824-96c1-47b60b740d00", "bc5038f7-23e0-4960-96da-33abaf5935ec", 100);
        internal static readonly PolicySetting Usb = new PolicySetting("USB 选择性暂停",
            "2a737441-1930-4402-8d77-b2bebba308a3", "48e6b7a6-50f5-4782-a5d4-53bb8f07e226", 1,
            "禁用", "启用");
        internal static readonly PolicySetting Network = new PolicySetting("现代待机联网",
            "fea3413e-7e05-4911-9a71-700331f1c294", "f15576e8-98b7-4186-b944-eafa664402d9", 2,
            "断开", "保持连接", "系统管理");
        internal static readonly PolicySetting[] All = { Lid, Cpu, Usb, Network };

        internal string Format(uint? value)
        {
            if (!value.HasValue || value > Maximum) return "未知";
            return this == Cpu ? value + "%" : Labels[value.Value];
        }
    }

    internal sealed class Preset
    {
        internal readonly PolicySetting Setting;
        internal readonly bool Ac;
        internal readonly uint Value;
        internal string Scope { get { return Ac ? "接通电源 AC" : "使用电池 DC"; } }
        internal string Title { get { return Scope + "  ·  " + Setting.Name + "  " + Setting.Format(Value); } }

        private Preset(PolicySetting setting, bool ac, uint value)
        {
            Setting = setting; Ac = ac; Value = value;
        }

        // Exactly one index per transaction. No arbitrary GUID, index or compound partial change.
        internal static readonly Preset[] All =
        {
            new Preset(PolicySetting.Cpu, false, 80), new Preset(PolicySetting.Cpu, false, 100),
            new Preset(PolicySetting.Cpu, true, 80), new Preset(PolicySetting.Cpu, true, 100),
            new Preset(PolicySetting.Lid, false, 1), new Preset(PolicySetting.Lid, true, 1),
            new Preset(PolicySetting.Usb, false, 1), new Preset(PolicySetting.Usb, true, 1)
        };
    }

    internal sealed class PowerDiff
    {
        internal readonly Guid Plan;
        internal readonly Preset Preset;
        internal readonly string DeviceKey;
        internal readonly uint Before;
        internal uint After { get { return Preset == null ? 0 : Preset.Value; } }
        internal bool Device { get { return Preset == null; } }

        internal PowerDiff(Guid plan, Preset preset, uint before, string deviceKey)
        {
            if (plan == Guid.Empty || (preset == null ?
                (before != 1 || !IsDigest(deviceKey)) :
                (Array.IndexOf(Preset.All, preset) < 0 || before > preset.Setting.Maximum ||
                 before == preset.Value || deviceKey != null))) throw new ArgumentException();
            Plan = plan; Preset = preset; Before = before; DeviceKey = deviceKey;
        }

        internal static bool IsDigest(string value)
        {
            return value != null && value.Length == 64 && Array.TrueForAll(value.ToCharArray(),
                c => (c >= '0' && c <= '9') || (c >= 'A' && c <= 'F'));
        }

        internal string Canonical
        {
            get
            {
                return string.Join("|", "v2", Plan.ToString("N"), Device ? "wake" : "index",
                    Device ? DeviceKey : Preset.Setting.Group.ToString("N"),
                    Device ? "-" : Preset.Setting.Setting.ToString("N"), Device ? "-" : Preset.Ac ? "AC" : "DC",
                    Before.ToString(CultureInfo.InvariantCulture), After.ToString(CultureInfo.InvariantCulture));
            }
        }
        internal string Fingerprint { get { return DryRunPlan.Digest(Canonical); } }

        internal string Describe(string name, bool rollback)
        {
            string oldValue = Device ? "允许" : Preset.Setting.Format(Before);
            string newValue = Device ? "禁止" : Preset.Setting.Format(After);
            return (Device ? "设备唤醒 · " + name + "（整机）" : Preset.Setting.Name + " · " + Preset.Scope) +
                "    " + (rollback ? newValue + " → " + oldValue : oldValue + " → " + newValue);
        }
    }

    internal sealed class ChangeRecord
    {
        internal readonly Guid Id;
        internal readonly DateTime Created;
        internal readonly PowerDiff Diff;
        internal readonly SnapshotState State;
        internal readonly string BackupHash;
        internal bool Interrupted
        {
            get { return State == SnapshotState.Executing || State == SnapshotState.RollingBack ||
                State == SnapshotState.RecoveryRequired; }
        }
        internal bool Restorable { get { return Interrupted || State == SnapshotState.Applied; } }
        internal string Fingerprint
        {
            get { return DryRunPlan.Digest(Id.ToString("N") + "|" + Created.Ticks.ToString(CultureInfo.InvariantCulture)
                + "|" + Diff.Canonical + "|" + BackupHash); }
        }
        internal ChangeRecord(Guid id, DateTime created, PowerDiff diff, string hash, SnapshotState state)
        {
            if (id == Guid.Empty || created.Kind != DateTimeKind.Utc || !PowerDiff.IsDigest(hash) ||
                !Enum.IsDefined(typeof(SnapshotState), state)) throw new ArgumentException();
            Id = id; Created = created; Diff = diff; BackupHash = hash; State = state;
        }
        internal ChangeRecord At(SnapshotState state) { return new ChangeRecord(Id, Created, Diff, BackupHash, state); }
    }
}
