using System;
using System.IO;
using System.Text;
using PowerDesk.Core;

namespace PowerDesk.Safety
{
    // Unprivileged preflight. This is not an authority for the elevated writer.
    // Keep the exact original values on disk before showing the first diff.
    internal sealed class ReviewTicket : IDisposable
    {
        internal readonly PowerDiff Diff;
        internal readonly ChangeRecord Restore;
        private readonly FileStream file;
        internal string Digest { get { return Restore == null ? Diff.Fingerprint : Restore.Fingerprint; } }

        internal ReviewTicket(PowerDiff diff, ChangeRecord restore)
        {
            if (diff == null || (restore != null && (!restore.Restorable || restore.Diff.Fingerprint != diff.Fingerprint)))
                throw new InvalidDataException();
            Diff = diff; Restore = restore;
            file = new FileStream(Path.Combine(Path.GetTempPath(), "PowerDesk-" + Guid.NewGuid().ToString("N") + ".review"),
                FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose);
            try { Write("Created"); }
            catch { Dispose(); throw; }
        }

        private string Data(string state) { return state + "|" + Diff.Canonical + "|" + Digest; }
        private void Write(string state)
        {
            byte[] data = Encoding.UTF8.GetBytes(Data(state));
            file.SetLength(0);
            file.Position = 0;
            file.Write(data, 0, data.Length);
            file.Flush(true);
        }

        private void Check(string state)
        {
            file.Position = 0;
            byte[] data = Encoding.UTF8.GetBytes(Data(state));
            if (file.Length != data.Length) throw new InvalidDataException();
            foreach (byte value in data) if (file.ReadByte() != value) throw new InvalidDataException();
        }

        internal string Lock()
        {
            Check("Created");
            Write("Locked");
            Check("Locked");
            return Digest;
        }
        public void Dispose() { file.Dispose(); }
    }
}
