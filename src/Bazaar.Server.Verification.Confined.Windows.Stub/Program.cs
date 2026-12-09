using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Bazaar.Server.Verification.Confined.Windows;

/// <summary>
/// Runs inside the dedicated user's logon, on the private desktop, inside the job. It sets a quiet error mode first, derives a write-restricted
/// token from its OWN token (no SeAssignPrimaryToken privilege needed for a restricted copy of the caller's token) and starts the real command
/// with it, so the command inherits the quiet error mode and a failed start is a silent exit code and never a dialog on the owner's screen
/// (spike S-CONFINED limit 6). The command's stdout and stderr go to a file opened here, in a directory the restricted token cannot write.
/// Modes: <c>run @args</c>, <c>probe @args</c> (the probe battery), <c>report-token</c> (prints whether this process is restricted and in a job).
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        _ = NativeStub.SetErrorMode(NativeStub.QuietErrorMode);
        if (args.Length == 0)
        {
            return 2;
        }

        try
        {
            return args[0] switch
            {
                "run" when args.Length > 1 => Run(StubProtocol.Read(args[1].TrimStart('@'))),
                "probe" when args.Length > 1 => ProbeBattery.Run(StubProtocol.Read(args[1].TrimStart('@'))),
                "report-token" => ReportToken(),
                _ => 2,
            };
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // A probe or run that cannot even start must leave evidence the host can read.
            var crash = Environment.GetEnvironmentVariable("BZRVF_CRASH_FILE");
            if (!string.IsNullOrEmpty(crash))
            {
                try
                {
                    File.WriteAllText(crash, e.ToString());
                }
                catch (IOException)
                {
                }
            }

            return StubProtocol.StubFailedExit;
        }
    }

    private static int ReportToken()
    {
        Console.Out.Write($"restricted={ProbeBattery.IsRestricted()} injob={ProbeBattery.IsInJob()}");
        return 0;
    }

    private static unsafe int Run(Dictionary<string, string> a)
    {
        var statusFile = a["statusFile"];
        try
        {
            var restrict = a["restrict"] == "1";
            var command = a["commandLine"];
            var workDir = a["workDir"];
            var sids = a["restrictSids"].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => new SecurityIdentifier(x)).ToList();

            // stdout and stderr share one file handle so the order of lines is the order the command wrote them.
            using var output = new FileStream(a["outputFile"], FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
            using var nul = new FileStream("NUL", FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var outHandle = output.SafeFileHandle.DangerousGetHandle();
            var nulHandle = nul.SafeFileHandle.DangerousGetHandle();
            _ = NativeStub.SetHandleInformation(outHandle, NativeStub.HandleFlagInherit, NativeStub.HandleFlagInherit);
            _ = NativeStub.SetHandleInformation(nulHandle, NativeStub.HandleFlagInherit, NativeStub.HandleFlagInherit);

            var si = new NativeStub.StartupInfo
            {
                Cb = Marshal.SizeOf<NativeStub.StartupInfo>(),
                Flags = NativeStub.StartfUseStdHandles,
                StdInput = nulHandle,
                StdOutput = outHandle,
                StdError = outHandle,
            };

            NativeStub.ProcessInformation pi;
            if (restrict)
            {
                if (!NativeStub.OpenProcessToken(NativeStub.GetCurrentProcess(), 0xF01FF, out var me))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenProcessToken");
                }

                var logon = LogonSid(me);
                if (logon is not null)
                {
                    sids.Add(logon);
                }

                var memory = new List<nint>();
                try
                {
                    var restricting = new NativeStub.SidAndAttributes[sids.Count];
                    for (var i = 0; i < restricting.Length; i++)
                    {
                        var bytes = new byte[sids[i].BinaryLength];
                        sids[i].GetBinaryForm(bytes, 0);
                        var p = Marshal.AllocHGlobal(bytes.Length);
                        Marshal.Copy(bytes, 0, p, bytes.Length);
                        memory.Add(p);
                        restricting[i].Sid = p;
                    }

                    nint restricted;
                    fixed (NativeStub.SidAndAttributes* pa = restricting)
                    {
                        if (!NativeStub.CreateRestrictedToken(me, NativeStub.DisableMaxPrivilege | NativeStub.WriteRestricted, 0, null, 0, 0, (uint)restricting.Length, pa, out restricted))
                        {
                            throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateRestrictedToken");
                        }
                    }

                    if (!NativeStub.CreateProcessAsUserW(restricted, null, command, 0, 0, true, NativeStub.CreateNoWindow, 0, workDir, ref si, out pi))
                    {
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateProcessAsUserW");
                    }

                    _ = NativeStub.CloseHandle(restricted);
                }
                finally
                {
                    foreach (var p in memory)
                    {
                        Marshal.FreeHGlobal(p);
                    }

                    _ = NativeStub.CloseHandle(me);
                }
            }
            else if (!NativeStub.CreateProcessW(null, command, 0, 0, true, NativeStub.CreateNoWindow, 0, workDir, ref si, out pi))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateProcessW");
            }

            _ = NativeStub.WaitForSingleObject(pi.Process, uint.MaxValue); // the host kills the job at the timeout
            _ = NativeStub.GetExitCodeProcess(pi.Process, out var code);
            _ = NativeStub.CloseHandle(pi.Thread);
            _ = NativeStub.CloseHandle(pi.Process);
            File.WriteAllText(statusFile, $"{StubProtocol.ChildExit} {unchecked((int)code)}");
            return 0;
        }
        catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException or KeyNotFoundException or ArgumentException)
        {
            try
            {
                File.WriteAllText(statusFile, $"{StubProtocol.StubFailed} {e.GetType().Name}: {e.Message}".ReplaceLineEndings(" "));
            }
            catch (IOException)
            {
            }

            return StubProtocol.StubFailedExit;
        }
    }

    internal static SecurityIdentifier? LogonSid(nint token)
    {
        _ = NativeStub.GetTokenInformation(token, 2 /* TokenGroups */, 0, 0, out var need);
        var memory = Marshal.AllocHGlobal(need);
        try
        {
            if (!NativeStub.GetTokenInformation(token, 2, memory, need, out _))
            {
                return null;
            }

            var count = Marshal.ReadInt32(memory);
            for (var i = 0; i < count; i++)
            {
                var entry = memory + 8 + (i * 16);
                var attributes = (uint)Marshal.ReadInt32(entry + 8);
                if ((attributes & 0xC0000000) == 0xC0000000) // SE_GROUP_LOGON_ID
                {
                    return new SecurityIdentifier(Marshal.ReadIntPtr(entry));
                }
            }

            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
    }
}
