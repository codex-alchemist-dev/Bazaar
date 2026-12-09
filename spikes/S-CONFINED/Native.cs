using System.Runtime.InteropServices;
using System.Security.Principal;

namespace ConfinedSpike;

/// <summary>Win32 declarations the spike needs. Throwaway code: no SafeHandles, errors surface as exceptions with the Win32 code.</summary>
internal static class Native
{
    public const uint LOGON32_LOGON_INTERACTIVE = 2;
    public const uint LOGON32_PROVIDER_DEFAULT = 0;
    public const uint DISABLE_MAX_PRIVILEGE = 0x1;
    public const uint WRITE_RESTRICTED = 0x8;
    public const uint CREATE_SUSPENDED = 0x4;
    public const uint CREATE_UNICODE_ENVIRONMENT = 0x400;
    public const uint CREATE_NO_WINDOW = 0x08000000;
    public const uint INFINITE = 0xFFFFFFFF;

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool LogonUserW(string user, string domain, string password, uint type, uint provider, out IntPtr token);

    [StructLayout(LayoutKind.Sequential)]
    public struct SID_AND_ATTRIBUTES { public IntPtr Sid; public uint Attributes; }

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern unsafe bool CreateRestrictedToken(IntPtr existing, uint flags, uint disableCount, SID_AND_ATTRIBUTES* disable,
        uint deleteCount, IntPtr deletePriv, uint restrictCount, SID_AND_ATTRIBUTES* restrict, out IntPtr newToken);

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, int len, out int needed);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct STARTUPINFOW
    {
        public int cb; public string? lpReserved; public string? lpDesktop; public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public uint dwProcessId, dwThreadId; }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool CreateProcessWithTokenW(IntPtr token, uint logonFlags, string? app, string cmdLine, uint creationFlags,
        IntPtr env, string? cwd, ref STARTUPINFOW si, out PROCESS_INFORMATION pi);

    [DllImport("kernel32.dll", SetLastError = true)] public static extern uint ResumeThread(IntPtr t);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GetExitCodeProcess(IntPtr h, out uint code);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool TerminateProcess(IntPtr h, uint code);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern IntPtr CreateJobObjectW(IntPtr attrs, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool SetInformationJobObject(IntPtr job, int cls, IntPtr info, int len);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool AssignProcessToJobObject(IntPtr job, IntPtr proc);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool TerminateJobObject(IntPtr job, uint code);

    [StructLayout(LayoutKind.Sequential)]
    public struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags; public UIntPtr MinWs, MaxWs; public uint ActiveProcessLimit; public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
        public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential)] public struct JOBOBJECT_BASIC_UI_RESTRICTIONS { public uint UIRestrictionsClass; }

    [DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);
    [DllImport("kernel32.dll")] public static extern IntPtr GetCurrentProcess();
    [DllImport("advapi32.dll", SetLastError = true)] public static extern bool OpenProcessToken(IntPtr proc, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool CreateProcessAsUserW(IntPtr token, string? app, string cmdLine, IntPtr pa, IntPtr ta, bool inherit, uint flags,
        IntPtr env, string? cwd, ref STARTUPINFOW si, out PROCESS_INFORMATION pi);

    // Local user management.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct USER_INFO_1
    {
        public string name; public string password; public uint password_age; public uint priv;
        public string? home_dir; public string? comment; public uint flags; public string? script_path;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] public static extern uint NetUserAdd(string? server, uint level, ref USER_INFO_1 buf, out uint parmErr);
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] public static extern uint NetUserDel(string? server, string name);
}

internal static class Desktops
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct SECURITY_ATTRIBUTES { public int nLength; public IntPtr lpSecurityDescriptor; public int bInheritHandle; }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern IntPtr CreateWindowStationW(string name, uint flags, uint access, ref SECURITY_ATTRIBUTES sa);
    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern IntPtr CreateDesktopW(string name, string? device, IntPtr devmode, uint flags, uint access, ref SECURITY_ATTRIBUTES sa);
    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)] static extern IntPtr GetProcessWindowStation();
    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)] static extern bool SetProcessWindowStation(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)] static extern bool CloseDesktop(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)] static extern bool CloseWindowStation(IntPtr h);

    /// <summary>A private window station and desktop that only the dedicated user, SYSTEM and the runner can open (never WinSta0).</summary>
    public sealed class Private : IDisposable
    {
        IntPtr _ws, _desk;
        public string Name { get; }
        public Private(System.Security.Principal.SecurityIdentifier user, IEnumerable<System.Security.Principal.SecurityIdentifier> extra)
        {
            Name = "bzrconf_" + Guid.NewGuid().ToString("N")[..8];
            using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
            var sd = new System.Security.AccessControl.RawSecurityDescriptor($"D:(A;;GA;;;{user.Value})(A;;GA;;;SY)(A;;GA;;;{me.User!.Value})" + string.Concat(extra.Select(e => $"(A;;GA;;;{e.Value})")));
            var bytes = new byte[sd.BinaryLength]; sd.GetBinaryForm(bytes, 0);
            var mem = System.Runtime.InteropServices.Marshal.AllocHGlobal(bytes.Length);
            try
            {
                System.Runtime.InteropServices.Marshal.Copy(bytes, 0, mem, bytes.Length);
                var sa = new SECURITY_ATTRIBUTES { nLength = System.Runtime.InteropServices.Marshal.SizeOf<SECURITY_ATTRIBUTES>(), lpSecurityDescriptor = mem };
                _ws = CreateWindowStationW(Name, 0, 0x10000000, ref sa);
                if (_ws == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error(), "CreateWindowStation");
                var old = GetProcessWindowStation();
                SetProcessWindowStation(_ws);
                try
                {
                    _desk = CreateDesktopW("d", null, IntPtr.Zero, 0, 0x10000000, ref sa);
                    if (_desk == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error(), "CreateDesktop");
                }
                finally { SetProcessWindowStation(old); }
            }
            finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(mem); }
        }
        public string DesktopSpec => Name + @"\d";
        public void Dispose() { if (_desk != IntPtr.Zero) CloseDesktop(_desk); if (_ws != IntPtr.Zero) CloseWindowStation(_ws); }
    }
}
