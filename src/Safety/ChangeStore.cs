using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using PowerDesk.Core;

namespace PowerDesk.Safety
{
    // Elevated operations never open the caller's preview, export path, TEMP or catalog.
    // Public records contain no names. Backups, receipts and scratch space are admin only.
    internal sealed class ChangeStore
    {
        private readonly string root;
        internal readonly string Private;
        private readonly bool trusted;

        private ChangeStore(string directory, bool system)
        {
            root = directory;
            Private = Path.Combine(root, "Private");
            trusted = system;
        }

        private static SecurityIdentifier Sid(WellKnownSidType type)
        {
            return new SecurityIdentifier(type, null);
        }

        private static readonly SecurityIdentifier Administrators = Sid(WellKnownSidType.BuiltinAdministratorsSid);
        private static readonly SecurityIdentifier SystemAccount = Sid(WellKnownSidType.LocalSystemSid);
        private static readonly SecurityIdentifier Users = Sid(WellKnownSidType.BuiltinUsersSid);
        private static readonly SecurityIdentifier CreatorOwner = Sid(WellKnownSidType.CreatorOwnerSid);
        private static readonly SecurityIdentifier TrustedInstaller =
            new SecurityIdentifier("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");

        internal bool MirrorDegraded { get; private set; }

        private static bool IsProtectedAcl(FileSystemSecurity acl)
        {
            IdentityReference owner = acl.GetOwner(typeof(SecurityIdentifier));
            if (owner == null || (!owner.Equals(Administrators) && !owner.Equals(SystemAccount) &&
                !owner.Equals(TrustedInstaller)))
                return false;
            foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType != AccessControlType.Allow) continue;
                if (rule.IdentityReference.Equals(Administrators) || rule.IdentityReference.Equals(SystemAccount) ||
                    rule.IdentityReference.Equals(TrustedInstaller)) continue;
                if (rule.IdentityReference.Equals(CreatorOwner) &&
                    (rule.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;
                // NTFS inherit-only ACEs on Program Files may encode GENERIC_READ | GENERIC_EXECUTE (0xA0000000).
                const uint allowedRead = (uint)(FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize) | 0xA0000000u;
                if (((uint)rule.FileSystemRights & ~allowedRead) != 0)
                    return false;
            }
            return true;
        }

        internal static bool IsProtectedLocation(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory)) return false;
            try
            {
                string full = Path.GetFullPath(directory);
                string rootPath = Path.GetPathRoot(full);
                if (string.IsNullOrEmpty(rootPath) || rootPath.Length != 3 ||
                    !((rootPath[0] >= 'A' && rootPath[0] <= 'Z') || (rootPath[0] >= 'a' && rootPath[0] <= 'z')) ||
                    rootPath[1] != ':' || rootPath[2] != '\\')
                    return false;
                if (new DriveInfo(rootPath).DriveType != DriveType.Fixed) return false;
                string trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (trimmed.Length <= 2 || !Directory.Exists(trimmed)) return false;
                for (string cursor = trimmed; !string.IsNullOrEmpty(cursor) &&
                    !string.Equals(cursor, rootPath, StringComparison.OrdinalIgnoreCase);
                    cursor = Path.GetDirectoryName(cursor))
                {
                    if ((File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0) return false;
                    if (!IsProtectedAcl(Directory.GetAccessControl(cursor))) return false;
                }
                return true;
            }
            catch (Exception) { return false; }
        }

        internal static bool IsProtectedExecutable(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return false;
            try
            {
                string full = Path.GetFullPath(filePath);
                if (!File.Exists(full)) return false;
                if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) return false;
                if (!IsProtectedLocation(Path.GetDirectoryName(full))) return false;
                return IsProtectedAcl(File.GetAccessControl(full));
            }
            catch (Exception) { return false; }
        }

        internal static bool RunningFromProtectedLocation()
        {
            System.Reflection.Assembly entry = System.Reflection.Assembly.GetEntryAssembly();
            return entry != null && IsProtectedExecutable(entry.Location);
        }

        private static void CheckAcl(string path, bool directory, bool allowRead)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new UnauthorizedAccessException();
            FileSystemSecurity acl = directory ? (FileSystemSecurity)Directory.GetAccessControl(path) : File.GetAccessControl(path);
            IdentityReference owner = acl.GetOwner(typeof(SecurityIdentifier));
            if ((!owner.Equals(Administrators) && !owner.Equals(SystemAccount)) ||
                (directory && !acl.AreAccessRulesProtected)) throw new UnauthorizedAccessException();
            foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType != AccessControlType.Allow || rule.IdentityReference.Equals(Administrators) ||
                    rule.IdentityReference.Equals(SystemAccount)) continue;
                if (!allowRead || !rule.IdentityReference.Equals(Users) ||
                    (rule.FileSystemRights & ~(FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize)) != 0)
                    throw new UnauthorizedAccessException();
            }
        }

        private static void SecureDirectory(string path, bool allowRead)
        {
            if (!Directory.Exists(path))
            {
                DirectorySecurity acl = new DirectorySecurity();
                acl.SetAccessRuleProtection(true, false);
                acl.SetOwner(Administrators);
                foreach (SecurityIdentifier sid in new[] { Administrators, SystemAccount, Users })
                {
                    if (sid.Equals(Users) && !allowRead) continue;
                    acl.AddAccessRule(new FileSystemAccessRule(sid, sid.Equals(Users) ?
                        FileSystemRights.ReadAndExecute : FileSystemRights.FullControl,
                        InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                        PropagationFlags.None, AccessControlType.Allow));
                }
                Directory.CreateDirectory(path, acl);
            }
            CheckAcl(path, true, allowRead);
        }

        // A split administrator token may default to the interactive user's SID
        // as file owner. Set the owner at creation, before any handle is released.
        internal static FileStream CreateProtected(string path, bool allowRead)
        {
            FileSecurity acl = new FileSecurity();
            acl.SetAccessRuleProtection(true, false);
            acl.SetOwner(Administrators);
            foreach (SecurityIdentifier sid in new[] { Administrators, SystemAccount })
                acl.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow));
            if (allowRead) acl.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.Read, AccessControlType.Allow));
            return new FileStream(path, FileMode.CreateNew, FileSystemRights.Write | FileSystemRights.Synchronize,
                FileShare.None, 4096, FileOptions.WriteThrough, acl);
        }

        private static string SystemRoot()
        {
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (string.IsNullOrEmpty(programs) || !Path.IsPathRooted(programs) ||
                (File.GetAttributes(programs) & FileAttributes.ReparsePoint) != 0) throw new UnauthorizedAccessException();
            return Path.Combine(programs, "PowerDesk.Snapshots.v2");
        }

        internal static ChangeRecord[] History()
        {
            ChangeStore store = new ChangeStore(SystemRoot(), true);
            if (!Directory.Exists(store.root)) return new ChangeRecord[0];
            CheckAcl(store.root, true, true);
            return store.ListPublic();
        }

#if SELFTEST
        internal Action BeforeIntentWrite { get; set; }

        internal static bool AcceptsDirectory(string path)
        {
            try { CheckAcl(path, true, true); return true; }
            catch (UnauthorizedAccessException) { return false; }
        }

        internal static ChangeStore Fixture(string directory)
        {
            ChangeStore store = new ChangeStore(directory, false);
            Directory.CreateDirectory(store.Private);
            return store;
        }
#else
        internal static ChangeStore Elevated()
        {
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                if (!new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator))
                    throw new UnauthorizedAccessException();
            ChangeStore store = new ChangeStore(SystemRoot(), true);
            SecureDirectory(store.root, true);
            SecureDirectory(store.Private, false);
            return store;
        }
#endif

        internal FileStream Acquire()
        {
            return new FileStream(Path.Combine(Private, "transaction.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }

        internal void Consume(Guid nonce)
        {
            if (nonce == Guid.Empty) throw new InvalidDataException();
            string path = Path.Combine(Private, nonce.ToString("N") + ".used");
            using (FileStream file = trusted ? CreateProtected(path, false) :
                new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.WriteByte(1);
                file.Flush(true);
            }
        }

        internal string Backup(Guid id) { return Path.Combine(Private, id.ToString("N") + ".pow"); }
        private string Record(Guid id) { return Path.Combine(Private, id.ToString("N") + ".xml"); }
        private string PublicRecord(Guid id) { return Path.Combine(root, id.ToString("N") + ".xml"); }

        // A separate, create-only chain in the administrator-only directory
        // survives a missing catalog entry or a replay of an older XML file.
        // Its authority comes from the ACL, never from the public checksum.
        private string Intent(Guid id, bool rollback)
        {
            return Path.Combine(Private, id.ToString("N") + (rollback ? ".restore.intent" : ".apply.intent"));
        }

        private enum IntentKind { Apply, Restore, VerifyOnly }

        private IntentKind Kind(ChangeRecord item, bool rollback)
        {
            if (!rollback) return IntentKind.Apply;
            // A stop between Executing and its receipt precedes every mutation.
            // Bind that distinction to the receipt, even after another restart.
            try { File.GetAttributes(Intent(item.Id, false)); }
            catch (FileNotFoundException) { return IntentKind.VerifyOnly; }
            return IntentKind.Restore;
        }

        private static byte[] IntentData(ChangeRecord item, IntentKind kind)
        {
            string prefix = kind == IntentKind.Apply ? "apply|" : kind == IntentKind.Restore ? "restore|" : "verify|";
            return Encoding.ASCII.GetBytes(prefix + item.Fingerprint);
        }

        internal void VerifyIntent(ChangeRecord item, bool rollback)
        {
            string path = Intent(item.Id, rollback);
            if (trusted) CheckAcl(path, false, false);
            byte[] expected = IntentData(item, Kind(item, rollback));
            using (FileStream file = File.OpenRead(path))
            {
                if (file.Length != expected.Length) throw new InvalidDataException();
                foreach (byte value in expected) if (file.ReadByte() != value) throw new InvalidDataException();
            }
        }

        // True only for a previous restore that could have changed a value.
        internal bool PersistIntent(ChangeRecord pending, bool rollback)
        {
            if (pending.State != (rollback ? SnapshotState.RollingBack : SnapshotState.Executing))
                throw new InvalidDataException();
            string path = Intent(pending.Id, rollback);
            bool resuming = rollback && File.Exists(path);
            IntentKind kind = Kind(pending, rollback);
            if (!resuming)
            {
                byte[] bytes = IntentData(pending, kind);
                // Publish only a complete, flushed receipt. A crash can leave a
                // scratch file, never a partial receipt that blocks recovery.
                string temp = Path.Combine(Private, Guid.NewGuid().ToString("N") + ".tmp");
                bool owned = false;
                try
                {
                    using (FileStream file = trusted ? CreateProtected(temp, false) :
                        new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        owned = true;
#if SELFTEST
                        if (BeforeIntentWrite != null) BeforeIntentWrite();
#endif
                        file.Write(bytes, 0, bytes.Length);
                        file.Flush(true);
                    }
                    File.Move(temp, path);
                    owned = false;
                }
                finally { if (owned) File.Delete(temp); }
            }
            VerifyIntent(pending, rollback);
            return resuming && kind == IntentKind.Restore;
        }

        internal void CheckIntents(ChangeRecord[] records)
        {
            var known = records.ToDictionary(r => r.Id);
            foreach (string path in Directory.GetFiles(Private, "*.intent"))
            {
                string file = Path.GetFileName(path);
                bool rollback = file.EndsWith(".restore.intent", StringComparison.Ordinal);
                Guid id;
                ChangeRecord record;
                if (file.Length < 32 || !Guid.TryParseExact(file.Substring(0, 32), "N", out id) ||
                    path != Intent(id, rollback) || !known.TryGetValue(id, out record) ||
                    record.State == SnapshotState.Created || record.State == SnapshotState.Locked ||
                    (rollback && (record.State == SnapshotState.Applied || record.State == SnapshotState.Executing)))
                    throw new InvalidDataException();
                VerifyIntent(record, rollback);
            }
            foreach (ChangeRecord record in records)
            {
                // An interruption can occur between persisting the pending state
                // and writing its intent. Only recovery may resolve that gap.
                if (record.State == SnapshotState.Applied && !File.Exists(Intent(record.Id, false)) ||
                    record.State == SnapshotState.RolledBack && !File.Exists(Intent(record.Id, true)))
                    throw new InvalidDataException();
            }
        }

        internal string Hash(Guid id)
        {
            string path = Backup(id);
            if (trusted) CheckAcl(path, false, false);
            using (FileStream file = File.OpenRead(path))
            using (SHA256 hash = SHA256.Create())
            {
                if (file.Length == 0 || file.Length > 16777216) throw new InvalidDataException();
                return BitConverter.ToString(hash.ComputeHash(file)).Replace("-", "");
            }
        }

        private static string Serialize(ChangeRecord record)
        {
            PowerDiff diff = record.Diff;
            XElement x = new XElement("snapshot", new XAttribute("version", 2), new XAttribute("id", record.Id),
                new XAttribute("created", record.Created), new XAttribute("state", record.State),
                new XAttribute("scheme", diff.Plan), new XAttribute("before", diff.Before), new XAttribute("after", diff.After),
                new XAttribute("powSha256", record.BackupHash), new XAttribute("diffSha256", record.Fingerprint));
            if (diff.Device) x.Add(new XAttribute("wakeDeviceSha256", diff.DeviceKey));
            else x.Add(new XAttribute("subgroup", diff.Preset.Setting.Group), new XAttribute("setting", diff.Preset.Setting.Setting),
                new XAttribute("ac", diff.Preset.Ac));
            x.Add(new XAttribute("checksum", DryRunPlan.Digest(x.ToString(SaveOptions.DisableFormatting))));
            return x.ToString(SaveOptions.DisableFormatting);
        }

        private static string ReadTextWithRetry(string path)
        {
            for (int attempt = 0; ; ++attempt)
            {
                try
                {
                    using (FileStream file = new FileStream(path, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete))
                    using (StreamReader reader = new StreamReader(file, new UTF8Encoding(false, true), false))
                    {
                        if (file.Length > 4096) throw new InvalidDataException();
                        return reader.ReadToEnd();
                    }
                }
                catch (IOException)
                {
                    if (attempt >= 3 || !File.Exists(path)) throw;
                    System.Threading.Thread.Sleep(25 * (attempt + 1));
                }
            }
        }

        private ChangeRecord LoadFile(Guid id, string path, bool allowRead)
        {
            if (trusted) CheckAcl(path, false, allowRead);
            string text = ReadTextWithRetry(path);
            XElement x;
            using (XmlReader reader = XmlReader.Create(new StringReader(text),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                x = XElement.Load(reader);
            string device = (string)x.Attribute("wakeDeviceSha256");
            Preset preset = device == null ? Preset.All.Single(p => p.Setting.Group == (Guid)x.Attribute("subgroup") &&
                p.Setting.Setting == (Guid)x.Attribute("setting") && p.Ac == (bool)x.Attribute("ac") &&
                p.Value == (uint)x.Attribute("after")) : null;
            PowerDiff diff = new PowerDiff((Guid)x.Attribute("scheme"), preset, (uint)x.Attribute("before"), device);
            ChangeRecord result = new ChangeRecord(id, (DateTime)x.Attribute("created"), diff, (string)x.Attribute("powSha256"),
                (SnapshotState)Enum.Parse(typeof(SnapshotState), (string)x.Attribute("state")));
            if (Serialize(result) != text) throw new InvalidDataException();
            return result;
        }

        internal ChangeRecord Load(Guid id)
        {
            return LoadFile(id, Record(id), false);
        }

        internal ChangeRecord[] List()
        {
            return Directory.GetFiles(Private, "*.xml")
                .Select(p => LoadFile(Guid.ParseExact(Path.GetFileNameWithoutExtension(p), "N"), p, false))
                .OrderByDescending(r => r.Created).ToArray();
        }

        internal ChangeRecord[] ListPublic()
        {
            return Directory.GetFiles(root, "*.xml")
                .Select(p => LoadFile(Guid.ParseExact(Path.GetFileNameWithoutExtension(p), "N"), p, true))
                .OrderByDescending(r => r.Created).ToArray();
        }

        private void WriteAtomically(string destination, byte[] bytes, bool allowRead, bool createOnly)
        {
            string temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (FileStream file = trusted ? CreateProtected(temp, allowRead) :
                    new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(bytes, 0, bytes.Length);
                    file.Flush(true);
                }
                for (int attempt = 0; ; ++attempt)
                {
                    try
                    {
                        if (createOnly || !File.Exists(destination)) File.Move(temp, destination);
                        else File.Replace(temp, destination, null);
                        return;
                    }
                    catch (IOException)
                    {
                        if (attempt >= 3) throw;
                        System.Threading.Thread.Sleep(25 * (attempt + 1));
                    }
                }
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        private string JournalMarker() { return Path.Combine(Private, ".journal.v2"); }

        private void EnsureJournalMarker()
        {
            string path = JournalMarker();
            if (File.Exists(path)) return;
            try
            {
                using (FileStream file = trusted ? CreateProtected(path, false) :
                    new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.WriteByte(2);
                    file.Flush(true);
                }
            }
            catch (IOException)
            {
                if (!File.Exists(path)) throw;
            }
        }

        // One-time verified upgrade from v0.1.0 (where XML records lived in root while
        // .pow backups and .intent receipts lived in Private). Never runs after the v2 marker exists.
        internal int MigrateLegacyRecords()
        {
            if (File.Exists(JournalMarker())) return 0;
            if (Directory.GetFiles(Private, "*.xml").Length > 0)
            {
                EnsureJournalMarker();
                return 0;
            }
            string[] publicFiles = Directory.GetFiles(root, "*.xml");
            if (publicFiles.Length == 0) return 0;
            int migrated = 0;
            foreach (string publicPath in publicFiles)
            {
                Guid id;
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(publicPath), "N", out id))
                    throw new InvalidDataException();
                ChangeRecord record = LoadFile(id, publicPath, true);
                if (Hash(id) != record.BackupHash) throw new InvalidDataException();
                bool hasApply = File.Exists(Intent(id, false));
                bool hasRestore = File.Exists(Intent(id, true));
                if (hasApply) VerifyIntent(record, false);
                if (hasRestore) VerifyIntent(record, true);
                if ((record.State == SnapshotState.Created || record.State == SnapshotState.Locked) &&
                    (hasApply || hasRestore))
                    throw new InvalidDataException();
                if (hasRestore && (record.State == SnapshotState.Applied || record.State == SnapshotState.Executing))
                    throw new InvalidDataException();
                if (record.State == SnapshotState.Applied && !hasApply) throw new InvalidDataException();
                if (record.State == SnapshotState.RolledBack && !hasRestore) throw new InvalidDataException();
                byte[] bytes = Encoding.UTF8.GetBytes(Serialize(record));
                WriteAtomically(Record(id), bytes, false, true);
                ChangeRecord saved = Load(id);
                if (saved.State != record.State || saved.Fingerprint != record.Fingerprint)
                    throw new InvalidDataException();
                migrated++;
            }
            EnsureJournalMarker();
            return migrated;
        }

        // Best-effort full reconciliation from the authoritative Private journal to the
        // unprivileged read-only mirror directory. Never aborts authoritative state.
        internal bool SyncPublicMirrors()
        {
            bool ok = true;
            HashSet<Guid> authoritative = new HashSet<Guid>();
            foreach (string privatePath in Directory.GetFiles(Private, "*.xml"))
            {
                Guid id = Guid.ParseExact(Path.GetFileNameWithoutExtension(privatePath), "N");
                authoritative.Add(id);
                ChangeRecord record = LoadFile(id, privatePath, false);
                string publicPath = PublicRecord(id);
                bool matches = false;
                if (File.Exists(publicPath))
                {
                    try
                    {
                        ChangeRecord current = LoadFile(id, publicPath, true);
                        matches = current.State == record.State && current.Fingerprint == record.Fingerprint;
                    }
                    catch (IOException) { ok = false; continue; }
                    catch (UnauthorizedAccessException) { ok = false; continue; }
                    catch (Exception) { matches = false; }
                }
                if (!matches)
                {
                    try
                    {
                        WriteAtomically(publicPath, Encoding.UTF8.GetBytes(Serialize(record)), true, false);
                    }
                    catch (IOException) { ok = false; }
                    catch (UnauthorizedAccessException) { ok = false; }
                }
            }
            foreach (string publicPath in Directory.GetFiles(root, "*.xml"))
            {
                Guid id;
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(publicPath), "N", out id) ||
                    !authoritative.Contains(id))
                {
                    try { File.Delete(publicPath); }
                    catch (IOException) { ok = false; }
                    catch (UnauthorizedAccessException) { ok = false; }
                }
            }
            MirrorDegraded = !ok;
            return ok;
        }

        internal ChangeRecord Save(ChangeRecord item)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(Serialize(item));
            // Authoritative journal lives strictly inside the administrator-only Private directory.
            WriteAtomically(Record(item.Id), bytes, false, item.State == SnapshotState.Created);
            EnsureJournalMarker();
            ChangeRecord saved = Load(item.Id);
            if (saved.State != item.State || saved.Fingerprint != item.Fingerprint) throw new InvalidDataException();
            // Best-effort read-only mirror for unprivileged UI; reader locks never abort authority.
            try
            {
                WriteAtomically(PublicRecord(item.Id), bytes, true, false);
                MirrorDegraded = false;
            }
            catch (IOException) { MirrorDegraded = true; }
            catch (UnauthorizedAccessException) { MirrorDegraded = true; }
            return saved;
        }
    }
}
