using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace ConfinedSpike;

/// <summary>
/// Runs inside the dedicated user's plain token (inside the job, on the private desktop). It sets a quiet error mode, derives a
/// write-restricted token from its OWN token (no SeAssignPrimaryToken needed for that) and starts the real child with it, so the child
/// inherits the quiet error mode and a failed start can never raise a dialog on the owner's screen.
/// args: exitFile restrictSidsCsv dotnet dll child resultFile work canary proxy other [smb]
/// </summary>
internal static unsafe class Stub
{
    public static int Run(string[] a)
    {
        Native.SetErrorMode(0x8007);
        var lines = File.ReadAllLines(a[0].TrimStart('@'));
        var exitFile = lines[0]; var sids = lines[1].Split(',').Select(x => new SecurityIdentifier(x)).ToList();
        string[] rest = ["raw", lines[2], lines[3]];
        string Q(string s) => "\"" + s + "\"";
        var raw = rest[0] == "raw";
        var cmd = raw ? rest[2] : string.Join(" ", rest.Select(Q));
        string work = raw ? rest[1] : rest[4];
        Native.OpenProcessToken(Native.GetCurrentProcess(), 0xF01FF, out var me);
        var logon = Launcher.LogonSid(me); if (logon is not null) sids.Add(logon);
        var mem = new List<IntPtr>();
        var arr = new Native.SID_AND_ATTRIBUTES[sids.Count];
        for (var i = 0; i < arr.Length; i++)
        {
            var b = new byte[sids[i].BinaryLength]; sids[i].GetBinaryForm(b, 0);
            var p = Marshal.AllocHGlobal(b.Length); Marshal.Copy(b, 0, p, b.Length); mem.Add(p); arr[i].Sid = p;
        }
        IntPtr tok;
        fixed (Native.SID_AND_ATTRIBUTES* pa = arr)
        {
            if (!Native.CreateRestrictedToken(me, Native.DISABLE_MAX_PRIVILEGE | Native.WRITE_RESTRICTED, 0, null, 0, IntPtr.Zero, (uint)arr.Length, pa, out tok))
            { File.WriteAllText(exitFile, "restrict-failed " + Marshal.GetLastWin32Error()); return 10; }
        }
        var si = new Native.STARTUPINFOW { cb = Marshal.SizeOf<Native.STARTUPINFOW>() };
        if (!Native.CreateProcessAsUserW(tok, null, cmd, IntPtr.Zero, IntPtr.Zero, false, Native.CREATE_NO_WINDOW, IntPtr.Zero, work, ref si, out var pi))
        { File.WriteAllText(exitFile, "create-failed " + Marshal.GetLastWin32Error()); return 11; }
        Native.WaitForSingleObject(pi.hProcess, 90000);
        Native.GetExitCodeProcess(pi.hProcess, out var code);
        File.WriteAllText(exitFile, "child-exit 0x" + code.ToString("X") + " logonSid=" + logon?.Value + " restricting=" + string.Join(";", sids.Select(x => x.Value)));
        return 0;
    }
}
