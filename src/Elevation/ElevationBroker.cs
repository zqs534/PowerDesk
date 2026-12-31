using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Reflection;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using PowerDesk.Core;
using PowerDesk.Interop;
using PowerDesk.Safety;
using PowerDesk.Parsers;

namespace PowerDesk.Elevation
{
    internal enum ElevationAction { ProbeAdmin = 1, SleepStudy, Requests, ApplyPolicy, DisableWake, RollbackPolicy, RestoreWake }

    internal sealed class ElevationBroker
    {
        private const string Switch = "--elevated";
        private static readonly string[] Names = { null, "probe-admin", "sleep-study", "requests",
            "apply-policy", "disable-wake", "rollback-policy", "restore-wake" };
        internal const int Limit = 2 * 1024 * 1024;
        private const int Header = 128;
        private const int TimeoutMs = 180000;
        private static readonly TimeSpan TicketLifetime = TimeSpan.FromMilliseconds(TimeoutMs);
        private static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(30);
        private const string MapPrefix = @"Local\PowerDesk-";
        private const int RecordSize = 17;
        private readonly string directory;
        private readonly Func<Guid, int> launch;

        internal static bool IsTicketValid(long expiryTicks, long nowTicks)
        {
            return nowTicks <= expiryTicks && expiryTicks <= nowTicks + TicketLifetime.Ticks + ClockSkew.Ticks;
        }

        // A credential prompt can run the child as another administrator.
        // Do not inherit an ambient DACL or grant access to other user sessions.
        private static MemoryMappedFileSecurity ChannelSecurity()
        {
            var security = new MemoryMappedFileSecurity();
            security.SetAccessRuleProtection(true, false);
            using (WindowsIdentity current = WindowsIdentity.GetCurrent())
            {
                foreach (SecurityIdentifier sid in new[] { current.User,
                    new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                    new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
                    security.AddAccessRule(new AccessRule<MemoryMappedFileRights>(sid,
                        MemoryMappedFileRights.ReadWrite | MemoryMappedFileRights.ReadPermissions, AccessControlType.Allow));
            }
            return security;
        }

        internal ElevationBroker() : this(Path.GetTempPath(), id => LaunchSelf(id, ElevationAction.ProbeAdmin)) { }

        // Injected only by the headless harness. No command text crosses this boundary.
        internal ElevationBroker(string directory, Func<Guid, int> launch)
        {
            this.directory = directory;
            this.launch = launch;
        }

        internal static bool TryValidate(string[] args, out Guid nonce)
        {
            nonce = Guid.Empty;
            return args != null && args.Length == 3 && args[0] == Switch && Array.IndexOf(Names, args[1]) > 0 &&
                Guid.TryParseExact(args[2], "N", out nonce) && nonce != Guid.Empty && args[2] == nonce.ToString("N");
        }

        private static int LaunchSelf(Guid nonce, ElevationAction action)
        {
#if SELFTEST
            throw new InvalidOperationException();
#else
            if (!Enum.IsDefined(typeof(ElevationAction), action) || nonce == Guid.Empty) return -1;
            ProcessStartInfo info = new ProcessStartInfo
            {
                FileName = Assembly.GetEntryAssembly().Location,
                WorkingDirectory = Environment.SystemDirectory,
                UseShellExecute = true,
                Verb = "runas",
                Arguments = string.Join(" ", Switch, Names[(int)action], nonce.ToString("N"))
            };
            using (Process child = Process.Start(info))
            {
                if (child == null || !child.WaitForExit(TimeoutMs)) return -1;
                return child.ExitCode;
            }
#endif
        }

        internal OperationResult<bool> Request(ElevationAction action)
        {
            if (action != ElevationAction.ProbeAdmin)
                return OperationResult<bool>.Fail(ErrorCode.InvalidInput, Strings.Get("Error.UnauthorizedAction"));
            Guid nonce = Guid.NewGuid();
            try
            {
                // Only the parent touches the file path. The OS closes and deletes it on
                // every exit path. The child receives a handle to a named mapping only.
                string path = Path.Combine(directory, "PowerDesk-" + nonce.ToString("N") + ".tmp");
                using (FileStream file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite,
                    FileShare.None, 4096, FileOptions.DeleteOnClose))
                using (MemoryMappedFile map = MemoryMappedFile.CreateFromFile(file, MapPrefix + nonce.ToString("N"),
                    RecordSize, MemoryMappedFileAccess.ReadWrite, ChannelSecurity(), HandleInheritability.None, true))
                using (MemoryMappedViewAccessor view = map.CreateViewAccessor(0, RecordSize, MemoryMappedFileAccess.Read))
                {
                    if (launch(nonce) != 0) return Denied();
                    byte[] echo = new byte[16];
                    view.ReadArray(0, echo, 0, echo.Length);
                    if (new Guid(echo) != nonce || view.ReadByte(16) != (byte)action) return Denied();
                    return OperationResult<bool>.Ok(true);
                }
            }
            catch (Exception) { return Denied(); }
        }

        private static OperationResult<bool> Denied()
        {
            return OperationResult<bool>.Fail(ErrorCode.Denied, Strings.Get("Error.ElevationDenied"));
        }

        internal static OperationResult<ReportChannel> Exchange(ElevationAction action, string digest)
        {
            return Transfer(action, digest, LaunchSelf);
        }

#if SELFTEST
        internal static OperationResult<ReportChannel> Simulate(ElevationAction action, Func<Guid, ElevationAction, int> child)
        {
            return Transfer(action, null, child);
        }

        internal static int SimulateReply(Guid nonce, ElevationAction action, ReportChannel reply, bool wrongNonce)
        {
            using (MemoryMappedFile map = MemoryMappedFile.OpenExisting(MapPrefix + nonce.ToString("N"), MemoryMappedFileRights.ReadWrite))
            using (MemoryMappedViewAccessor view = map.CreateViewAccessor(0, Header + Limit))
            {
                if (!Matches(view, 0, nonce, action)) return 3;
                return Reply(view, wrongNonce ? Guid.NewGuid() : nonce, action, reply);
            }
        }
#endif

        private static OperationResult<ReportChannel> Transfer(ElevationAction action, string digest, Func<Guid, ElevationAction, int> start)
        {
            if (!Enum.IsDefined(typeof(ElevationAction), action) || action == ElevationAction.ProbeAdmin ||
                (action >= ElevationAction.ApplyPolicy ? !PowerDiff.IsDigest(digest) : digest != null))
                return Failed(ErrorCode.InvalidInput);
            Guid nonce = Guid.NewGuid();
            try
            {
                using (MemoryMappedFile map = MemoryMappedFile.CreateNew(MapPrefix + nonce.ToString("N"), Header + Limit,
                    MemoryMappedFileAccess.ReadWrite, MemoryMappedFileOptions.None, ChannelSecurity(), HandleInheritability.None))
                using (MemoryMappedViewAccessor view = map.CreateViewAccessor())
                {
                    view.WriteArray(0, nonce.ToByteArray(), 0, 16);
                    view.Write(16, (byte)action);
                    if (digest != null) view.WriteArray(17, Encoding.ASCII.GetBytes(digest), 0, 64);
                    view.Write(81, DateTime.UtcNow.Add(TicketLifetime).Ticks);
                    view.Flush();
                    int code;
                    try { code = start(nonce, action); }
                    finally { view.Write(16, (byte)0); }
                    if (code != 0)
                        return Failed(code == 10 ? ErrorCode.Conflict : code == 11 ? ErrorCode.RecoveryRequired :
                            code == 12 ? ErrorCode.Integrity : code == 13 ? ErrorCode.ProcessFailed : ErrorCode.Denied);
                    int count = view.ReadInt32(108);
                    if (!Matches(view, 90, nonce, action) || count <= 0 || count > Limit) return Failed(ErrorCode.Integrity);
                    byte[] bytes = new byte[count];
                    view.ReadArray(Header, bytes, 0, count);
                    ReportChannel result = ReportChannel.Decode(action, bytes);
                    if (digest != null)
                    {
                        return VerifyCompletedMirror(action, nonce, digest, result, ChangeStore.History);
                    }
                    return OperationResult<ReportChannel>.Ok(result);
                }
            }
            catch (InvalidDataException) { return Failed(ErrorCode.Integrity); }
            catch (EndOfStreamException) { return Failed(ErrorCode.Integrity); }
            catch (Exception) { return Failed(ErrorCode.Denied); }
        }

        private static bool Matches(MemoryMappedViewAccessor view, int start, Guid nonce, ElevationAction action)
        {
            byte[] echo = new byte[16];
            view.ReadArray(start, echo, 0, echo.Length);
            return new Guid(echo) == nonce && view.ReadByte(start + 16) == (byte)action;
        }

        private static int Reply(MemoryMappedViewAccessor view, Guid nonce, ElevationAction action, ReportChannel reply)
        {
            byte[] payload = reply.Encode(action);
            if (payload.Length > Limit || view.ReadByte(16) != (byte)action || view.ReadInt32(108) != 0) return 4;
            // Retire the request before publishing its reply. This mapping is
            // transport only. The protected journal arbitrates actual writes.
            view.Write(16, (byte)0);
            view.WriteArray(Header, payload, 0, payload.Length);
            view.Write(108, payload.Length);
            view.WriteArray(90, nonce.ToByteArray(), 0, 16);
            view.Write(106, (byte)action);
            view.Flush();
            return 0;
        }

        private static bool IsDevice(ElevationAction a)
        {
            return a == ElevationAction.DisableWake || a == ElevationAction.RestoreWake;
        }
        private static bool IsRollback(ElevationAction a)
        {
            return a == ElevationAction.RollbackPolicy || a == ElevationAction.RestoreWake;
        }

        internal static string ErrorKey(ErrorCode error)
        {
            return error == ErrorCode.Conflict ? "Error.Conflict" :
                error == ErrorCode.RecoveryRequired ? "Error.RecoveryRequired" :
                error == ErrorCode.Integrity ? "Error.Integrity" :
                error == ErrorCode.ProcessFailed ? "Error.ProcessFailed" :
                error == ErrorCode.Unavailable ? "Error.MirrorLag" : "Error.Denied";
        }

        internal static OperationResult<ReportChannel> VerifyCompletedMirror(ElevationAction action, Guid nonce,
            string digest, ReportChannel result, Func<ChangeRecord[]> readHistory)
        {
            bool rollback = IsRollback(action);
            bool device = IsDevice(action);
            SnapshotState expected = rollback ? SnapshotState.RolledBack : SnapshotState.Applied;
            for (int attempt = 0; attempt < 4; ++attempt)
            {
                ChangeRecord[] records;
                try { records = readHistory(); }
                catch (IOException)
                {
                    if (attempt < 3) { System.Threading.Thread.Sleep(50 * (attempt + 1)); continue; }
                    return Failed(result.MirrorDegraded ? ErrorCode.Unavailable : ErrorCode.Integrity);
                }
                ChangeRecord record = records.SingleOrDefault(r => r.Id == result.Completed);
                if (record != null)
                {
                    if (record.Diff.Device != device || (rollback ?
                        record.Fingerprint != digest :
                        record.Id != nonce || record.Diff.Fingerprint != digest))
                        return Failed(ErrorCode.Integrity);
                    if (record.State == expected) return OperationResult<ReportChannel>.Ok(result);
                    bool lagging = rollback ?
                        (record.State == SnapshotState.Applied || record.State == SnapshotState.RollingBack) :
                        (record.State == SnapshotState.Created || record.State == SnapshotState.Locked ||
                         record.State == SnapshotState.Executing);
                    if (!lagging) return Failed(ErrorCode.Integrity);
                }
                if (attempt < 3) System.Threading.Thread.Sleep(50 * (attempt + 1));
            }
            return Failed(result.MirrorDegraded ? ErrorCode.Unavailable : ErrorCode.Integrity);
        }

        private static OperationResult<ReportChannel> Failed(ErrorCode error)
        {
            return OperationResult<ReportChannel>.Fail(error, Redactor.SafeText(Strings.Get(ErrorKey(error))));
        }

        internal static int Handle(string[] args, Func<ChangeRecord, string, bool, bool> confirm = null)
        {
            Guid nonce;
            if (!TryValidate(args, out nonce)) return 2;
            try
            {
                OperationResult<bool> admin = new WindowsPowerProbe().ReadAdministrator();
                if (!admin.Success || !admin.Value) return 3;
                ElevationAction action = (ElevationAction)Array.IndexOf(Names, args[1]);
                if (action == ElevationAction.ProbeAdmin) return WriteProbeResult(nonce);
#if SELFTEST
                return 3;
#else
                using (MemoryMappedFile map = MemoryMappedFile.OpenExisting(MapPrefix + nonce.ToString("N"),
                    MemoryMappedFileRights.ReadWrite))
                using (MemoryMappedViewAccessor view = map.CreateViewAccessor(0, Header + Limit))
                {
                    long expiry = view.ReadInt64(81);
                    Func<bool> valid = () => Matches(view, 0, nonce, action) && IsTicketValid(expiry, DateTime.UtcNow.Ticks);
                    if (!valid()) return 3;
                    ReportChannel reply = new ReportChannel();
                    ChangeStore store = ChangeStore.Elevated();
                    ProcessRunner runner = new ProcessRunner(store.Private);
                    if (action == ElevationAction.SleepStudy)
                    {
                        var result = runner.CollectSleep(new SleepStudyParser());
                        if (!result.Success) return 13;
                        reply.Sessions = result.Value.ToArray();
                        try
                        {
                            using (store.Acquire())
                            {
                                store.MigrateLegacyRecords();
                                ChangeRecord[] rs = store.List();
                                store.CheckIntents(rs);
                                store.SyncPublicMirrors();
                            }
                        }
                        catch (Exception) { }
                    }
                    else if (action == ElevationAction.Requests)
                    {
                        var output = runner.Run(ReadOnlyCommand.Requests, 12000);
                        if (!output.Success || !string.IsNullOrWhiteSpace(output.Value.StandardError)) return 13;
                        using (StringReader reader = new StringReader(output.Value.StandardOutput))
                        {
                            var result = new PowerRequestsParser().Parse(reader);
                            if (!result.Success) return 13;
                            reply.Requests = result.Value.ToArray();
                        }
                        try
                        {
                            using (store.Acquire())
                            {
                                store.MigrateLegacyRecords();
                                ChangeRecord[] rs = store.List();
                                store.CheckIntents(rs);
                                store.SyncPublicMirrors();
                            }
                        }
                        catch (Exception) { }
                    }
                    else
                    {
                        if (confirm == null) return 3;
                        byte[] bytes = new byte[64];
                        view.ReadArray(17, bytes, 0, bytes.Length);
                        string digest = Encoding.ASCII.GetString(bytes);
                        WindowsPowerPlanTarget target = new WindowsPowerPlanTarget(store, (record, name, back) =>
                            valid() && confirm(record, name, back) && valid());
                        var result = target.Run(nonce, digest, IsDevice(action), IsRollback(action));
                        if (!result.Success)
                            return result.Error == ErrorCode.Conflict ? 10 : result.Error == ErrorCode.RecoveryRequired ? 11 :
                                result.Error == ErrorCode.Denied ? 3 : 12;
                        for (int attempt = 0; store.MirrorDegraded && attempt < 3; ++attempt)
                        {
                            System.Threading.Thread.Sleep(60);
                            try { using (store.Acquire()) { store.SyncPublicMirrors(); } }
                            catch (Exception) { break; }
                        }
                        reply.Completed = result.Value.Id;
                        reply.MirrorDegraded = store.MirrorDegraded;
                    }
                    if (!Matches(view, 0, nonce, action)) return 4;
                    return Reply(view, nonce, action, reply);
                }
#endif
            }
            catch (Exception) { return 4; }
        }

        internal static int WriteProbeResult(Guid nonce)
        {
            using (MemoryMappedFile map = MemoryMappedFile.OpenExisting(MapPrefix + nonce.ToString("N"),
                MemoryMappedFileRights.Write))
            using (MemoryMappedViewAccessor view = map.CreateViewAccessor(0, RecordSize, MemoryMappedFileAccess.Write))
            {
                view.WriteArray(0, nonce.ToByteArray(), 0, 16);
                view.Write(16, (byte)ElevationAction.ProbeAdmin);
                view.Flush();
            }
            return 0;
        }
    }
}
