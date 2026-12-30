using System;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using PowerDesk.Core;

#if SELFTEST
namespace PowerDesk.Safety
{
    // Private local catalog. The checksum detects corruption, not a malicious file owner.
    internal sealed class SnapshotCatalog
    {
        private readonly string root;

        internal SnapshotCatalog(string directory)
        {
            root = Path.GetFullPath(directory);
        }

        internal FileStream Acquire()
        {
            Directory.CreateDirectory(root);
            return new FileStream(Path.Combine(root, ".lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
        }

        internal SnapshotMetadata[] List()
        {
            string[] files = Directory.GetFiles(root, "*.xml");
            Array.Sort(files, StringComparer.Ordinal);
            return Array.ConvertAll(files, delegate(string file)
            {
                return Load(Guid.ParseExact(Path.GetFileNameWithoutExtension(file), "N"));
            });
        }

        private string FileName(Guid id) { return Path.Combine(root, id.ToString("N") + ".xml"); }

        private static string Serialize(SnapshotMetadata item)
        {
            XElement xml = new XElement("snapshot",
                new XAttribute("version", 1), new XAttribute("id", item.Id),
                new XAttribute("createdUtc", item.CreatedUtc), new XAttribute("state", item.State),
                new XAttribute("original", item.OriginalPlan));
            if (item.LockedPlan != null)
            {
                xml.Add(new XAttribute("target", item.LockedPlan.After),
                    new XAttribute("diffSha256", item.LockedPlan.Fingerprint));
            }
            xml.Add(new XAttribute("checksum", DryRunPlan.Digest(xml.ToString(SaveOptions.DisableFormatting))));
            return xml.ToString(SaveOptions.DisableFormatting);
        }

        internal SnapshotMetadata Load(Guid id)
        {
            string text;
            using (FileStream file = File.OpenRead(FileName(id)))
            using (StreamReader reader = new StreamReader(file, new UTF8Encoding(false, true), false))
            {
                if (file.Length > 4096) throw new InvalidDataException();
                text = reader.ReadToEnd();
            }
            XElement xml;
            XmlReaderSettings safe = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using (XmlReader reader = XmlReader.Create(new StringReader(text), safe)) xml = XElement.Load(reader);
            SnapshotState state;
            if (!Enum.TryParse((string)xml.Attribute("state"), out state) ||
                !Enum.IsDefined(typeof(SnapshotState), state) || xml.Attribute("original") == null ||
                xml.Attribute("createdUtc") == null) throw new InvalidDataException();
            Guid original = (Guid)xml.Attribute("original");
            Guid? target = (Guid?)xml.Attribute("target");
            DateTime created = (DateTime)xml.Attribute("createdUtc");
            if (id == Guid.Empty || original == Guid.Empty || target == Guid.Empty || target == original ||
                created.Kind != DateTimeKind.Utc || target.HasValue != (state != SnapshotState.Created))
                throw new InvalidDataException();
            SnapshotMetadata item = new SnapshotMetadata(id, created, original, state, target);
            // Canonical comparison checks ID, schema, locked diff, state and all attributes.
            if (Serialize(item) != text) throw new InvalidDataException();
            return item;
        }

        internal SnapshotMetadata Save(SnapshotMetadata item)
        {
            string path = FileName(item.Id);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            byte[] data = Encoding.UTF8.GetBytes(Serialize(item));
            bool created = false;
            try
            {
                using (FileStream file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    file.Write(data, 0, data.Length);
                    file.Flush(true);
                }
                if (item.State == SnapshotState.Created) File.Move(temp, path);
                else File.Replace(temp, path, null);
                return item;
            }
            finally { if (created && File.Exists(temp)) File.Delete(temp); }
        }
    }
}
#endif
