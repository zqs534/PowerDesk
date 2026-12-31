using System;
using System.IO;
using System.Text;
using PowerDesk.Core;
using PowerDesk.Safety;

namespace PowerDesk.Elevation
{
    // Explicit typed transport. No raw XML, command text, exception strings,
    // deserialization callbacks or file paths pass through the shared view.
    internal sealed class ReportChannel
    {
        internal SleepSession[] Sessions;
        internal PowerRequest[] Requests;
        internal Guid Completed;
        internal bool MirrorDegraded;

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        private static void CheckAction(ElevationAction action)
        {
            if (action != ElevationAction.SleepStudy && action != ElevationAction.Requests &&
                action != ElevationAction.ApplyPolicy && action != ElevationAction.RollbackPolicy &&
                action != ElevationAction.DisableWake && action != ElevationAction.RestoreWake)
                throw new InvalidDataException();
        }

        // Bound the byte count before allocating or decoding a shared label.
        private static void WriteLabel(BinaryWriter writer, string label)
        {
            byte[] bytes = Utf8.GetBytes(label);
            if (bytes.Length == 0 || bytes.Length > 480) throw new InvalidDataException();
            writer.Write((ushort)bytes.Length);
            writer.Write(bytes);
        }

        private static string ReadLabel(BinaryReader reader)
        {
            int count = reader.ReadUInt16();
            if (count == 0 || count > 480) throw new InvalidDataException();
            byte[] bytes = reader.ReadBytes(count);
            if (bytes.Length != count) throw new EndOfStreamException();
            string value = Utf8.GetString(bytes);
            if (value.Length > 160) throw new InvalidDataException();
            return Redactor.Label(value);
        }

        private static void WriteTime(BinaryWriter w, TimeSpan? t) { w.Write(t.HasValue ? t.Value.Ticks : -1L); }
        private static TimeSpan? ReadTime(BinaryReader r)
        {
            long ticks = r.ReadInt64();
            if (ticks < -1 || ticks > TimeSpan.FromDays(365).Ticks) throw new InvalidDataException();
            return ticks == -1 ? null : (TimeSpan?)TimeSpan.FromTicks(ticks);
        }

        private static void WriteStamp(BinaryWriter w, DateTimeOffset? t)
        {
            w.Write(t.HasValue ? t.Value.UtcTicks : -1L);
        }
        private static DateTimeOffset? ReadStamp(BinaryReader r)
        {
            long ticks = r.ReadInt64();
            if (ticks == -1) return null;
            long margin = TimeSpan.FromDays(1).Ticks;
            if (ticks < margin || ticks > DateTimeOffset.MaxValue.Ticks - margin) throw new InvalidDataException();
            return new DateTimeOffset(ticks, TimeSpan.Zero).ToLocalTime();
        }
        private static double? Percent(BinaryReader r)
        {
            double number = r.ReadDouble();
            if (number == -101) return null;
            if (!(number >= -100 && number <= 100)) throw new InvalidDataException();
            return number;
        }
        private static int Count(BinaryReader r)
        {
            int count = r.ReadInt32();
            if (count < 0 || count > 4096) throw new InvalidDataException();
            return count;
        }

        internal byte[] Encode(ElevationAction action)
        {
            CheckAction(action);
            using (MemoryStream data = new MemoryStream())
            using (BinaryWriter writer = new BinaryWriter(data, Encoding.UTF8))
            {
                if (action == ElevationAction.SleepStudy)
                {
                    if (Sessions == null || Sessions.Length > 4096) throw new InvalidDataException();
                    writer.Write(Sessions.Length);
                    foreach (SleepSession s in Sessions)
                    {
                        WriteStamp(writer, s.Start); WriteStamp(writer, s.End); WriteTime(writer, s.Duration);
                        WriteLabel(writer, Redactor.Label(s.Type));
                        writer.Write(s.EnergyChangeMWh ?? long.MinValue);
                        writer.Write(s.EnergyChangePercent ?? -101);
                        writer.Write(s.DripsPercent ?? -101);
                        if (s.Offenders.Count > 128) throw new InvalidDataException();
                        writer.Write(s.Offenders.Count);
                        foreach (Offender o in s.Offenders)
                        {
                            WriteLabel(writer, Redactor.OwnerLabel(o.Name));
                            WriteLabel(writer, Redactor.Label(o.Type));
                            WriteTime(writer, o.ActiveTime);
                            writer.Write(o.ActivePercent ?? -101);
                        }
                        if (data.Length > ElevationBroker.Limit) throw new InvalidDataException();
                    }
                }
                else if (action == ElevationAction.Requests)
                {
                    if (Requests == null || Requests.Length > 4096) throw new InvalidDataException();
                    writer.Write(Requests.Length);
                    foreach (PowerRequest p in Requests)
                    {
                        if (!Enum.IsDefined(typeof(RequestKind), p.Kind) || p.Kind == RequestKind.Unknown ||
                            !Enum.IsDefined(typeof(RequestOwner), p.OwnerKind)) throw new InvalidDataException();
                        writer.Write((byte)p.Kind);
                        writer.Write((byte)p.OwnerKind);
                        WriteLabel(writer, Redactor.OwnerLabel(p.Owner));
                    }
                }
                else
                {
                    writer.Write(Completed.ToByteArray());
                    writer.Write((byte)(MirrorDegraded ? 1 : 0));
                }
                return data.ToArray();
            }
        }

        internal static ReportChannel Decode(ElevationAction action, byte[] bytes)
        {
            CheckAction(action);
            if (bytes == null || bytes.Length == 0 || bytes.Length > ElevationBroker.Limit) throw new InvalidDataException();
            ReportChannel reply = new ReportChannel();
            using (MemoryStream data = new MemoryStream(bytes))
            using (BinaryReader reader = new BinaryReader(data, new UTF8Encoding(false, true)))
            {
                if (action == ElevationAction.SleepStudy)
                {
                    reply.Sessions = new SleepSession[Count(reader)];
                    for (int i = 0; i < reply.Sessions.Length; ++i)
                    {
                        SleepSession s = new SleepSession { Start = ReadStamp(reader), End = ReadStamp(reader),
                            Duration = ReadTime(reader), Type = ReadLabel(reader) };
                        long delta = reader.ReadInt64();
                        if (delta != long.MinValue && (delta <= -int.MaxValue || delta >= int.MaxValue))
                            throw new InvalidDataException();
                        if (delta != long.MinValue) s.EnergyChangeMWh = delta;
                        s.EnergyChangePercent = Percent(reader);
                        s.DripsPercent = Percent(reader);
                        if (s.DripsPercent < 0 || s.End < s.Start ||
                            (s.Start.HasValue && s.End.HasValue && s.End - s.Start != s.Duration))
                            throw new InvalidDataException();
                        int size = Count(reader);
                        if (size > 128) throw new InvalidDataException();
                        for (int j = 0; j < size; ++j)
                        {
                            Offender entry = new Offender { Name = ReadLabel(reader),
                                Type = ReadLabel(reader), ActiveTime = ReadTime(reader), ActivePercent = Percent(reader) };
                            if (entry.ActivePercent < 0) throw new InvalidDataException();
                            s.Offenders.Add(entry);
                        }
                        reply.Sessions[i] = s;
                    }
                }
                else if (action == ElevationAction.Requests)
                {
                    reply.Requests = new PowerRequest[Count(reader)];
                    for (int i = 0; i < reply.Requests.Length; ++i)
                    {
                        PowerRequest p = new PowerRequest { Kind = (RequestKind)reader.ReadByte(),
                            OwnerKind = (RequestOwner)reader.ReadByte(), Owner = ReadLabel(reader) };
                        if (p.Kind == RequestKind.Unknown || !Enum.IsDefined(typeof(RequestKind), p.Kind) ||
                            !Enum.IsDefined(typeof(RequestOwner), p.OwnerKind))
                            throw new InvalidDataException();
                        reply.Requests[i] = p;
                    }
                }
                else
                {
                    reply.Completed = new Guid(reader.ReadBytes(16));
                    byte degraded = reader.ReadByte();
                    if (reply.Completed == Guid.Empty || degraded > 1) throw new InvalidDataException();
                    reply.MirrorDegraded = degraded == 1;
                }
                if (data.Position != data.Length) throw new InvalidDataException();
            }
            return reply;
        }
    }
}
