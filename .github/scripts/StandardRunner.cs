// CI bootstrap only. Never linked into PowerDesk or SelfTest.
// The hosted Windows account starts with Administrators enabled. Launch only
// the fixed verification script with that SID deny-only and privileges removed.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

internal static class StandardRunner
{
    // winnt.h, securitybaseapi.h, processthreadsapi.h
    [StructLayout(LayoutKind.Sequential)]
    private struct SidAttributes { internal IntPtr Sid; internal uint Attributes; }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        internal uint Size;
        internal IntPtr Reserved, Desktop, Title;
        internal uint X, Y, Width, Height, Columns, Rows, Fill, Flags;
        internal ushort Show, ReservedSize;
        internal IntPtr Data, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo { internal IntPtr Process, Thread; internal uint ProcessId, ThreadId; }

    // minwinbase.h, winuser.h and sddl.h
    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes { internal uint Size; internal IntPtr Descriptor; internal int Inherit; }
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr pointer);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, uint revision,
        out IntPtr descriptor, IntPtr length);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr GetProcessWindowStation();
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern IntPtr CreateWindowStationW(string name, uint flags, uint access, ref SecurityAttributes security);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern IntPtr CreateDesktopW(string name, IntPtr device, IntPtr mode, uint flags,
        uint access, ref SecurityAttributes security);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetProcessWindowStation(IntPtr station);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetThreadDesktop(IntPtr desktop);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll")] private static extern bool CloseWindowStation(IntPtr station);

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint timeout);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr handle, out int code);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CreateRestrictedToken(IntPtr token, uint flags, uint count, ref SidAttributes disabled,
        uint deleteCount, IntPtr deleted, uint restrictCount, IntPtr restricted, out IntPtr result);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetTokenInformation(IntPtr token, int kind, ref SidAttributes label, int length);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetTokenInformation(IntPtr token, int kind, ref IntPtr value, int length);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern bool CreateProcessAsUserW(IntPtr token, string app, StringBuilder args,
        IntPtr processAttributes, IntPtr threadAttributes, bool inherit, uint flags, IntPtr environment,
        string directory, ref StartupInfo startup, out ProcessInfo process);

    private static byte[] Bytes(SecurityIdentifier sid)
    {
        byte[] buffer = new byte[sid.BinaryLength];
        sid.GetBinaryForm(buffer, 0);
        return buffer;
    }

    private static int Fail(string stage)
    {
        int error = Marshal.GetLastWin32Error();
        Console.Error.WriteLine("CI token setup failed ({0}, Win32 {1}).", stage, error);
        return 1;
    }

    // TOKEN_OWNER and TOKEN_DEFAULT_DACL each contain a single pointer.
    private static bool SetDefault(IntPtr token, int kind, byte[] bytes)
    {
        GCHandle data = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            IntPtr pointer = data.AddrOfPinnedObject();
            return SetTokenInformation(token, kind, ref pointer, IntPtr.Size);
        }
        finally { data.Free(); }
    }

    private static int Main(string[] args)
    {
        if (args.Length != 0 || !File.Exists(@".github\scripts\Verify.ps1")) return 2;
        IntPtr token = IntPtr.Zero, limited = IntPtr.Zero;
        GCHandle admin = GCHandle.Alloc(Bytes(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)), GCHandleType.Pinned);
        byte[] medium = Bytes(new SecurityIdentifier("S-1-16-8192"));
        GCHandle level = GCHandle.Alloc(medium, GCHandleType.Pinned);
        try
        {
            const uint tokenRights = 0x0001 | 0x0002 | 0x0008 | 0x0080; // assign primary, duplicate, query, adjust default
            const uint disableMaxPrivilege = 1, groupIntegrity = 0x20;
            const int tokenIntegrityLevel = 25;
            SidAttributes deny = new SidAttributes { Sid = admin.AddrOfPinnedObject() };
            SidAttributes integrity = new SidAttributes { Sid = level.AddrOfPinnedObject(), Attributes = groupIntegrity };
            if (!OpenProcessToken(GetCurrentProcess(), tokenRights, out token)) return Fail("open");
            if (!CreateRestrictedToken(token, disableMaxPrivilege, 1, ref deny, 0, IntPtr.Zero,
                0, IntPtr.Zero, out limited)) return Fail("restrict");
            if (!SetTokenInformation(limited, tokenIntegrityLevel, ref integrity,
                Marshal.SizeOf(typeof(SidAttributes)) + medium.Length)) return Fail("integrity");
            // The hosted admin's default owner and ACL may rely on Administrators,
            // now deny-only. Set defaults for new objects on this child token only.
            const int tokenOwner = 4, tokenDefaultDacl = 6;
            SecurityIdentifier user;
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent()) user = identity.User;
            string access = "D:P(A;;GA;;;SY)(A;;GA;;;" + user.Value + ")";
            RawAcl acl = new RawSecurityDescriptor(access).DiscretionaryAcl;
            byte[] raw = new byte[acl.BinaryLength];
            acl.GetBinaryForm(raw, 0);
            if (!SetDefault(limited, tokenOwner, Bytes(user))) return Fail("owner");
            if (!SetDefault(limited, tokenDefaultDacl, raw)) return Fail("default acl");
            return VerifyOnPrivateDesktop(limited, access);
        }
        finally
        {
            if (limited != IntPtr.Zero) CloseHandle(limited);
            if (token != IntPtr.Zero) CloseHandle(token);
            level.Free();
            admin.Free();
        }
    }

    private static int VerifyOnPrivateDesktop(IntPtr limited, string access)
    {
        // A medium-integrity child cannot assume access to the runner service's
        // desktop. Give it a new, noninteractive station. Leave existing ACLs alone.
        const uint createOnly = 1, genericAll = 0x10000000;
        IntPtr previous = GetProcessWindowStation(), previousDesktop = GetThreadDesktop(GetCurrentThreadId());
        if (previous == IntPtr.Zero || previousDesktop == IntPtr.Zero) return Fail("desktop context");
        string name = "PowerDesk" + Guid.NewGuid().ToString("N");
        SecurityAttributes security = new SecurityAttributes { Size = (uint)Marshal.SizeOf(typeof(SecurityAttributes)) };
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(
            access + "S:(ML;;NW;;;ME)", 1, out security.Descriptor, IntPtr.Zero))
            return Fail("desktop security");
        IntPtr station = IntPtr.Zero, desktop = IntPtr.Zero;
        StartupInfo start = new StartupInfo { Size = (uint)Marshal.SizeOf(typeof(StartupInfo)) };
        ProcessInfo child = new ProcessInfo();
        try
        {
            station = CreateWindowStationW(name, createOnly, genericAll, ref security);
            if (station == IntPtr.Zero) return Fail("station");
            if (!SetProcessWindowStation(station)) return Fail("select station");
            try
            {
                desktop = CreateDesktopW("Default", IntPtr.Zero, IntPtr.Zero, 0, genericAll, ref security);
                if (desktop == IntPtr.Zero) return Fail("desktop");
            }
            finally
            {
                if (!SetProcessWindowStation(previous) || !SetThreadDesktop(previousDesktop))
                    throw new InvalidOperationException("Could not restore the CI desktop context.");
            }
            start.Desktop = Marshal.StringToHGlobalUni(name + @"\Default");
            const uint noWindow = 0x08000000;
            string shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            StringBuilder command = new StringBuilder("\"" + shell +
                "\" -NoLogo -NonInteractive -NoProfile -File .\\.github\\scripts\\Verify.ps1");
            if (!CreateProcessAsUserW(limited, shell, command, IntPtr.Zero, IntPtr.Zero,
                false, noWindow, IntPtr.Zero, Environment.CurrentDirectory, ref start, out child)) return Fail("launch");
            int result;
            if (WaitForSingleObject(child.Process, uint.MaxValue) != 0 || !GetExitCodeProcess(child.Process, out result)) return 1;
            return result;
        }
        finally
        {
            if (child.Thread != IntPtr.Zero) CloseHandle(child.Thread);
            if (child.Process != IntPtr.Zero) CloseHandle(child.Process);
            if (start.Desktop != IntPtr.Zero) Marshal.FreeHGlobal(start.Desktop);
            if (desktop != IntPtr.Zero) CloseDesktop(desktop);
            if (station != IntPtr.Zero) CloseWindowStation(station);
            LocalFree(security.Descriptor);
        }
    }
}
