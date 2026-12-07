using System.ComponentModel;
using System.Diagnostics;
using Bazaar.Server.Processes;

namespace Bazaar.Server.Vms.WindowsSandbox;

/// <summary>
/// Runs <c>hcsdiag list</c> with <see cref="Process"/>. <c>hcsdiag</c> needs an administrator or a Hyper-V Administrators member, while
/// <c>wsb start</c> fails from an elevated process (spike S-WSB step 9), so the server stays non-elevated and may run this one call through
/// an elevation prefix such as <c>sudo</c>: <c>new ProcessHcsDiagRunner("sudo.exe", ["hcsdiag.exe"])</c>. Without privilege the lookup fails closed.
/// </summary>
/// <param name="executable">The program to start.</param>
/// <param name="leadingArguments">Arguments placed before <c>list</c>, for example the real <c>hcsdiag.exe</c> behind <c>sudo</c>.</param>
/// <param name="limits">Time and output limits; null is <see cref="DefaultLimits"/>.</param>
public sealed class ProcessHcsDiagRunner(string executable = "hcsdiag.exe", IReadOnlyList<string>? leadingArguments = null, BoundedProcessOptions? limits = null) : IHcsDiagRunner
{
    /// <summary>The default limits (setting <c>Bazaar:Vms:WindowsSandbox:HcsDiagTimeout</c>): one minute (it only lists compute systems) and 1 Mi characters per stream.</summary>
    public static BoundedProcessOptions DefaultLimits { get; } = new(TimeSpan.FromMinutes(1), 1024 * 1024);

    private readonly BoundedProcessOptions _limits = (limits ?? DefaultLimits).Validated();

    /// <inheritdoc />
    public async Task<string> ListAsync(CancellationToken ct)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in leadingArguments ?? [])
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.ArgumentList.Add("list");

        Process process;
        try
        {
            process = Process.Start(startInfo) ?? throw new WindowsSandboxVmIdException($"Could not start '{executable}'.");
        }
        catch (Win32Exception ex)
        {
            throw new WindowsSandboxVmIdException($"Could not start '{executable}': {ex.Message}");
        }

        using (process)
        {
            var result = await BoundedProcess.RunAsync(process, _limits, ct).ConfigureAwait(false);
            if (result.TimedOut)
            {
                throw new WindowsSandboxVmIdException($"hcsdiag list timed out after {_limits.Timeout.TotalSeconds:0} s and its process tree was killed.") { TimedOut = true };
            }

            if (result.OutputExceeded)
            {
                throw new WindowsSandboxVmIdException($"hcsdiag list wrote more than {_limits.MaxOutputChars} characters and its process tree was killed.") { OutputExceeded = true };
            }

            if (result.ExitCode != 0)
            {
                throw new WindowsSandboxVmIdException($"hcsdiag list failed with exit code {result.ExitCode}: {result.StandardError.Trim()}");
            }

            return result.StandardOutput;
        }
    }
}
