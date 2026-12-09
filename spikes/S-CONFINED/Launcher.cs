using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace ConfinedSpike;

/// <summary>A dedicated local user: created with NetUserAdd, deleted by name. Holds no group beyond Users.</summary>
internal sealed class LocalUser : IDisposable
{
    public string Name { get; }
    public string Password { get; }
    public SecurityIdentifier Sid { get; }

    LocalUser(string name, string password, SecurityIdentifier sid) { Name = name; Password = password; Sid = sid; }

    public static LocalUser Create(string prefix)
    {
        var name = prefix + RandomNumberGenerator.GetHexString(6).ToLowerInvariant();
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18)) + "aA1!";
        var info = new Native.USER_INFO_1 { name = name, password = password, priv = 1 /* USER_PRIV_USER */, flags = 0x0001 | 0x10000 /* UF_SCRIPT | UF_DONT_EXPIRE_PASSWD */ };
        var rc = Native.NetUserAdd(null, 1, ref info, out _);
        if (rc != 0) throw new InvalidOperationException($"NetUserAdd failed: {rc}");
        var sid = (SecurityIdentifier)new NTAccount(name).Translate(typeof(SecurityIdentifier));
        return new LocalUser(name, password, sid);
    }

    public static void DeleteByName(string name) => Native.NetUserDel(null, name);
    public void Dispose() => DeleteByName(Name);
}

internal sealed record LaunchResult(uint ExitCode, bool TimedOut, bool InJob);

internal static class Launcher
{
    /// <summary>
    /// Logs the dedicated user on, optionally write-restricts the token (restricting SIDs = <paramref name="restrictSids"/>), creates the
    /// process suspended with CreateProcessWithTokenW, puts it in a kill-on-close job and resumes it.
    /// </summary>
    public static unsafe LaunchResult Run(LocalUser user, string commandLine, string workDir, bool writeRestricted,
        IReadOnlyList<SecurityIdentifier> restrictSids, TimeSpan timeout, IReadOnlyDictionary<string, string> env)
    => RunOn(user, commandLine, workDir, writeRestricted, restrictSids, timeout, env);

    static unsafe LaunchResult RunOn(LocalUser user, string commandLine, string workDir, bool writeRestricted,
        IReadOnlyList<SecurityIdentifier> restrictSids, TimeSpan timeout, IReadOnlyDictionary<string, string> env)
    {
        if (!Native.LogonUserW(user.Name, ".", user.Password, Native.LOGON32_LOGON_INTERACTIVE, Native.LOGON32_PROVIDER_DEFAULT, out var logon))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "LogonUserW");
        var token = logon;
        var allSids = new List<SecurityIdentifier>(restrictSids);
        { var ls = LogonSid(logon); if (ls is not null) allSids.Add(ls); }
        using var desk = new Desktops.Private(user.Sid, allSids);
        var desktop = desk.DesktopSpec;
        var sidMem = new List<IntPtr>();
        try
        {
            if (writeRestricted)
            {
                var arr = new Native.SID_AND_ATTRIBUTES[allSids.Count];
                for (var i = 0; i < arr.Length; i++)
                {
                    var b = new byte[allSids[i].BinaryLength]; allSids[i].GetBinaryForm(b, 0);
                    var p = Marshal.AllocHGlobal(b.Length); Marshal.Copy(b, 0, p, b.Length); sidMem.Add(p);
                    arr[i] = new Native.SID_AND_ATTRIBUTES { Sid = p };
                }
                fixed (Native.SID_AND_ATTRIBUTES* pa = arr)
                {
                    if (!Native.CreateRestrictedToken(logon, Native.DISABLE_MAX_PRIVILEGE | Native.WRITE_RESTRICTED, 0, null, 0, IntPtr.Zero,
                            (uint)arr.Length, pa, out token))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateRestrictedToken");
                }
            }

            var block = new StringBuilder();
            foreach (var kv in env) block.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
            block.Append('\0');
            var envMem = Marshal.StringToHGlobalUni(block.ToString());
            var job = Native.CreateJobObjectW(IntPtr.Zero, null);
            try
            {
                var lim = new Native.JOBOBJECT_EXTENDED_LIMIT_INFORMATION { LimitFlags = 0x2000 | 0x8 | 0x100 | 0x400 /* DIE_ON_UNHANDLED_EXCEPTION: no WER popup */, ActiveProcessLimit = 32, ProcessMemoryLimit = (UIntPtr)(1024UL * 1024 * 1024) };
                var lp = Marshal.AllocHGlobal(Marshal.SizeOf(lim)); Marshal.StructureToPtr(lim, lp, false);
                Native.SetInformationJobObject(job, 9, lp, Marshal.SizeOf(lim)); Marshal.FreeHGlobal(lp);
                var ui = new Native.JOBOBJECT_BASIC_UI_RESTRICTIONS { UIRestrictionsClass = 0xFF };
                var up = Marshal.AllocHGlobal(4); Marshal.StructureToPtr(ui, up, false);
                Native.SetInformationJobObject(job, 4, up, 4); Marshal.FreeHGlobal(up);

                var si = new Native.STARTUPINFOW { cb = Marshal.SizeOf<Native.STARTUPINFOW>(), lpDesktop = desktop };
                if (!Native.CreateProcessWithTokenW(token, 0, null, commandLine,
                        Native.CREATE_SUSPENDED | Native.CREATE_UNICODE_ENVIRONMENT | Native.CREATE_NO_WINDOW, envMem, workDir, ref si, out var pi))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateProcessWithTokenW");
                var inJob = Native.AssignProcessToJobObject(job, pi.hProcess);
                var jobErr = inJob ? 0 : Marshal.GetLastWin32Error();
                if (!inJob) { Native.TerminateProcess(pi.hProcess, 1); throw new Win32Exception(jobErr, "AssignProcessToJobObject (fail closed: process killed)"); }
                Native.ResumeThread(pi.hThread);
                var wait = Native.WaitForSingleObject(pi.hProcess, (uint)timeout.TotalMilliseconds);
                var timedOut = wait == 0x102;
                if (timedOut) Native.TerminateJobObject(job, 1);
                Native.GetExitCodeProcess(pi.hProcess, out var code);
                Native.CloseHandle(pi.hThread); Native.CloseHandle(pi.hProcess);
                return new LaunchResult(code, timedOut, inJob);
            }
            finally { Native.CloseHandle(job); Marshal.FreeHGlobal(envMem); } // kill-on-close reaps anything left
        }
        finally
        {
            if (token != logon) Native.CloseHandle(token);
            Native.CloseHandle(logon);
            foreach (var p in sidMem) Marshal.FreeHGlobal(p);
        }
    }

    internal static SecurityIdentifier? LogonSid(IntPtr token)
    {
        Native.GetTokenInformation(token, 2, IntPtr.Zero, 0, out var need);
        var mem = Marshal.AllocHGlobal(need);
        try
        {
            if (!Native.GetTokenInformation(token, 2, mem, need, out _)) return null;
            var count = Marshal.ReadInt32(mem);
            for (var i = 0; i < count; i++)
            {
                var p = mem + 8 + i * 16;
                var attr = (uint)Marshal.ReadInt32(p + 8);
                if ((attr & 0xC0000000) == 0xC0000000) return new SecurityIdentifier(Marshal.ReadIntPtr(p));
            }
            return null;
        }
        finally { Marshal.FreeHGlobal(mem); }
    }

    /// <summary>Drops inherited ACEs (so Users, Authenticated Users and Everyone from a parent folder do not apply) but keeps what is already granted.</summary>
    public static void ProtectAcl(string dir, SecurityIdentifier keep)
    {
        var di = new DirectoryInfo(dir);
        var sec = di.GetAccessControl();
        sec.SetAccessRuleProtection(true, false); // drop every inherited ACE (Users, Authenticated Users, Everyone, SYSTEM...)
        foreach (FileSystemAccessRule r in sec.GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList()) sec.RemoveAccessRuleSpecific(r);
        using var me = WindowsIdentity.GetCurrent();
        foreach (var s in new[] { keep, me.User!, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) })
            sec.AddAccessRule(new FileSystemAccessRule(s, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        di.SetAccessControl(sec);
    }

    public static void GrantRead(string dir, params SecurityIdentifier[] sids)
    {
        var di = new DirectoryInfo(dir);
        var sec = di.GetAccessControl();
        foreach (var s in sids)
            sec.AddAccessRule(new FileSystemAccessRule(s, FileSystemRights.ReadAndExecute, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        di.SetAccessControl(sec);
    }

    public static void GrantModify(string dir, params SecurityIdentifier[] sids)
    {
        var di = new DirectoryInfo(dir);
        var sec = di.GetAccessControl();
        foreach (var s in sids)
            sec.AddAccessRule(new FileSystemAccessRule(s, FileSystemRights.Modify | FileSystemRights.Synchronize,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        di.SetAccessControl(sec);
    }
}

