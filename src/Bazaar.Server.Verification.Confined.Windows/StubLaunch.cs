using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace Bazaar.Server.Verification.Confined.Windows;

/// <summary>One start of the stub under the dedicated user.</summary>
/// <param name="CommandLine">The full command line the stub starts with the restricted token (or the plain one for the positive control).</param>
/// <param name="WorkDirectory">The directory the command runs in and may write to.</param>
/// <param name="Restricted">True derives a write-restricted token. False is the positive control (same user, plain token, filters still on).</param>
/// <param name="Timeout">The wall-clock limit; the job is terminated at it.</param>
/// <param name="Environment">The complete environment of the stub and the command.</param>
internal sealed record StubRun(string CommandLine, string WorkDirectory, bool Restricted, TimeSpan Timeout, IReadOnlyDictionary<string, string> Environment);

/// <summary>What one stub start observed. <see cref="StubFailure"/> is set when the command could not be started; it is never a command exit code.</summary>
internal sealed record StubRunResult(bool TimedOut, int? ExitCode, string? StubFailure, string Output, bool JobLimitsOk, string JobDetail);

/// <summary>
/// The launch path proved by spike S-CONFINED: log the dedicated user on, create the stub suspended with <c>CreateProcessWithTokenW</c> on a private
/// desktop, put it into a kill-on-close job before it runs, resume it and wait. Everything the run created (control directory, desktop, token, job)
/// is released in a <c>finally</c>, and the job's close ends anything left. The thread's error mode is quiet for the whole launch, so a failed start can
/// never raise a hard-error dialog on the owner's screen.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class StubLaunch(
    ConfinedWindowsOptions options,
    LocalUser user,
    SecurityIdentifier workSid,
    string controlRoot,
    string dotnetHost,
    string stubDll)
{
    internal StubRunResult Run(StubRun run, CancellationToken ct)
    {
        _ = NativeMethods.SetThreadErrorMode(NativeMethods.QuietErrorMode, out var previousMode);
        var control = Path.Combine(controlRoot, "run-" + Guid.NewGuid().ToString("N")[..12]);
        nint logon = 0;
        nint job = 0;
        nint environment = 0;
        ConfinedDesktop? desktop = null;
        try
        {
            _ = Directory.CreateDirectory(control);
            AclHelper.Protect(control, user.Sid); // the restricted token holds none of these SIDs, so the command cannot write here (status, output, arguments)
            var statusFile = Path.Combine(control, "status.txt");
            var outputFile = Path.Combine(control, "output.txt");
            var argumentsFile = Path.Combine(control, "stub.args");

            var restricting = new List<SecurityIdentifier>
            {
                workSid,
                new(WellKnownSidType.WorldSid, null),
                new(WellKnownSidType.BuiltinUsersSid, null),
                new(WellKnownSidType.AuthenticatedUserSid, null),
                new(WellKnownSidType.LocalSystemSid, null),
            };
            StubProtocol.Write(
                argumentsFile,
                new Dictionary<string, string>
                {
                    ["statusFile"] = statusFile,
                    ["outputFile"] = outputFile,
                    ["restrict"] = run.Restricted ? "1" : "0",
                    ["restrictSids"] = string.Join(',', restricting.Select(s => s.Value)),
                    ["workDir"] = run.WorkDirectory,
                    ["commandLine"] = run.CommandLine,
                });

            if (!NativeMethods.LogonUserW(user.Name, ".", user.Password, NativeMethods.Logon32LogonInteractive, NativeMethods.Logon32ProviderDefault, out logon))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "LogonUserW");
            }

            var allowed = new List<SecurityIdentifier>(restricting) { user.Sid };
            if (LogonSidOf(logon) is { } logonSid)
            {
                allowed.Add(logonSid);
            }

            desktop = new ConfinedDesktop(allowed);
            job = CreateJob(out var limitsOk, out var limitsDetail);
            environment = Marshal.StringToHGlobalUni(EnvironmentBlock(run.Environment));

            var stubLine = CommandLineQuoter.Build(dotnetHost, [stubDll, "run", "@" + argumentsFile]);
            var startup = new NativeMethods.StartupInfo { Cb = Marshal.SizeOf<NativeMethods.StartupInfo>(), Desktop = desktop.DesktopSpec };
            if (!NativeMethods.CreateProcessWithTokenW(
                    logon,
                    0,
                    null,
                    stubLine,
                    NativeMethods.CreateSuspended | NativeMethods.CreateUnicodeEnvironment | NativeMethods.CreateNoWindow,
                    environment,
                    run.WorkDirectory,
                    ref startup,
                    out var process))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateProcessWithTokenW (needs SeImpersonatePrivilege and the Secondary Logon service)");
            }

            try
            {
                if (!NativeMethods.AssignProcessToJobObject(job, process.Process))
                {
                    var error = Marshal.GetLastWin32Error();
                    _ = NativeMethods.TerminateProcess(process.Process, 1);
                    throw new Win32Exception(error, "AssignProcessToJobObject (fail closed: the stub was killed before it ran)");
                }

                _ = NativeMethods.ResumeThread(process.Thread);
                var timedOut = WaitFor(process.Process, job, run.Timeout, ct);
                _ = NativeMethods.GetExitCodeProcess(process.Process, out var stubExit);
                var output = ReadTail(outputFile, options.MaxOutputBytes);
                if (timedOut)
                {
                    return new StubRunResult(true, -1, null, output, limitsOk, limitsDetail);
                }

                return ParseStatus(statusFile, stubExit, output, limitsOk, limitsDetail);
            }
            finally
            {
                _ = NativeMethods.CloseHandle(process.Thread);
                _ = NativeMethods.CloseHandle(process.Process);
            }
        }
        finally
        {
            if (job != 0)
            {
                _ = NativeMethods.TerminateJobObject(job, 1); // anything the command left behind (compiler servers, node reuse) ends here
                _ = NativeMethods.CloseHandle(job);
            }

            if (environment != 0)
            {
                Marshal.FreeHGlobal(environment);
            }

            desktop?.Dispose();
            if (logon != 0)
            {
                _ = NativeMethods.CloseHandle(logon);
            }

            DeleteDirectory(control);
            _ = NativeMethods.SetThreadErrorMode(previousMode, out _);
        }
    }

    private static bool WaitFor(nint process, nint job, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                _ = NativeMethods.TerminateJobObject(job, 1);
                _ = NativeMethods.WaitForSingleObject(process, 10000);
                return true;
            }

            var slice = (uint)Math.Min(250, remaining.TotalMilliseconds);
            if (NativeMethods.WaitForSingleObject(process, slice) != NativeMethods.WaitTimeout)
            {
                return false;
            }

            if (ct.IsCancellationRequested)
            {
                _ = NativeMethods.TerminateJobObject(job, 1);
                _ = NativeMethods.WaitForSingleObject(process, 10000);
                ct.ThrowIfCancellationRequested();
            }
        }
    }

    private static StubRunResult ParseStatus(string statusFile, uint stubExit, string output, bool limitsOk, string limitsDetail)
    {
        if (File.Exists(statusFile))
        {
            var text = File.ReadAllText(statusFile).Trim();
            if (text.StartsWith(StubProtocol.ChildExit + " ", StringComparison.Ordinal)
                && int.TryParse(text[(StubProtocol.ChildExit.Length + 1)..], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var exit))
            {
                return new StubRunResult(false, exit, null, output, limitsOk, limitsDetail);
            }

            return new StubRunResult(false, null, text, output, limitsOk, limitsDetail);
        }

        return new StubRunResult(false, null, $"the stub exited with 0x{stubExit:X8} and wrote no status (it did not start the command)", output, limitsOk, limitsDetail);
    }

    private nint CreateJob(out bool limitsOk, out string detail)
    {
        var job = NativeMethods.CreateJobObjectW(0, null);
        if (job == 0)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateJobObject");
        }

        var limit = new NativeMethods.JobExtendedLimitInformation
        {
            LimitFlags = NativeMethods.JobLimitFlags,
            ActiveProcessLimit = (uint)options.ActiveProcessLimit,
            ProcessMemoryLimit = (nuint)((ulong)options.ProcessMemoryLimitMb * 1024 * 1024),
        };
        var size = Marshal.SizeOf<NativeMethods.JobExtendedLimitInformation>();
        var memory = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(limit, memory, false);
            if (!NativeMethods.SetInformationJobObject(job, NativeMethods.JobObjectExtendedLimitInformation, memory, size))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "SetInformationJobObject(limits)");
            }

            // Read the limits back: Full is only ever reported for what the OS says it holds (doc 50 section 2.1).
            Marshal.WriteInt64(memory, 0);
            if (!NativeMethods.QueryInformationJobObject(job, NativeMethods.JobObjectExtendedLimitInformation, memory, size, out _))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "QueryInformationJobObject(limits)");
            }

            var back = Marshal.PtrToStructure<NativeMethods.JobExtendedLimitInformation>(memory);
            limitsOk = (back.LimitFlags & NativeMethods.JobLimitFlags) == NativeMethods.JobLimitFlags
                && back.ActiveProcessLimit == limit.ActiveProcessLimit
                && back.ProcessMemoryLimit == limit.ProcessMemoryLimit;
            detail = $"flags=0x{back.LimitFlags:X} activeProcesses={back.ActiveProcessLimit} processMemory={back.ProcessMemoryLimit}";
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }

        // Every UI restriction: no clipboard, no desktop or display changes, no handles to windows outside the job, no system parameter changes.
        var ui = Marshal.AllocHGlobal(4);
        try
        {
            Marshal.WriteInt32(ui, 0xFF);
            if (!NativeMethods.SetInformationJobObject(job, NativeMethods.JobObjectBasicUiRestrictions, ui, 4))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "SetInformationJobObject(ui)");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(ui);
        }

        return job;
    }

    private static string EnvironmentBlock(IReadOnlyDictionary<string, string> environment)
    {
        var block = new StringBuilder();
        foreach (var pair in environment.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (pair.Key.Contains('=', StringComparison.Ordinal) || pair.Key.Contains('\0', StringComparison.Ordinal) || pair.Value.Contains('\0', StringComparison.Ordinal))
            {
                throw new ArgumentException($"The environment variable '{pair.Key}' is not valid.", nameof(environment));
            }

            block.Append(pair.Key).Append('=').Append(pair.Value).Append('\0');
        }

        return block.Append('\0').ToString();
    }

    private static string ReadTail(string file, int max)
    {
        if (!File.Exists(file))
        {
            return string.Empty;
        }

        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var skipped = stream.Length > max ? stream.Length - max : 0;
        _ = stream.Seek(skipped, SeekOrigin.Begin);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var text = reader.ReadToEnd();
        return skipped > 0 ? $"[output truncated: the first {skipped} bytes were dropped]\n{text}" : text;
    }

    private static void DeleteDirectory(string path)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }

                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }
    }

    internal static SecurityIdentifier? LogonSidOf(nint token)
    {
        _ = NativeMethods.GetTokenInformation(token, 2 /* TokenGroups */, 0, 0, out var need);
        var memory = Marshal.AllocHGlobal(need);
        try
        {
            if (!NativeMethods.GetTokenInformation(token, 2, memory, need, out _))
            {
                return null;
            }

            var count = Marshal.ReadInt32(memory);
            for (var i = 0; i < count; i++)
            {
                var entry = memory + 8 + (i * 16);
                if (((uint)Marshal.ReadInt32(entry + 8) & 0xC0000000) == 0xC0000000)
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
