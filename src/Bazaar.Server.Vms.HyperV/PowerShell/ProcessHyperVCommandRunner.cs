using System.ComponentModel;
using System.Diagnostics;
using Bazaar.Server.Processes;

namespace Bazaar.Server.Vms.HyperV.PowerShell;

/// <summary>
/// Runs <c>powershell.exe</c> (Windows PowerShell 5.1, which ships the Hyper-V module) with <see cref="Process"/>. Arguments go through
/// <see cref="ProcessStartInfo.ArgumentList"/>, so nothing is shell-parsed. A cancelled call, a call past its time limit and a call that writes
/// more than the output cap all kill the whole process tree (<see cref="BoundedProcess"/>); the last two throw a <see cref="HyperVCommandException"/>.
/// </summary>
public sealed class ProcessHyperVCommandRunner(string executable = "powershell.exe", BoundedProcessOptions? limits = null) : IHyperVCommandRunner
{
    /// <summary>The default limits (setting <c>Bazaar:Vms:HyperV:CommandTimeout</c>): 15 minutes, since a call may copy a disk, and 8 Mi characters per stream.</summary>
    public static BoundedProcessOptions DefaultLimits { get; } = new(TimeSpan.FromMinutes(15), 8 * 1024 * 1024);

    private readonly BoundedProcessOptions _limits = (limits ?? DefaultLimits).Validated();

    /// <inheritdoc />
    public async Task<HyperVCommandResult> RunAsync(IReadOnlyList<string> arguments, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = StartProcess(startInfo);
        var result = await BoundedProcess.RunAsync(process, _limits, ct).ConfigureAwait(false);
        if (result.TimedOut)
        {
            throw new HyperVCommandException($"'{executable}' timed out after {_limits.Timeout.TotalSeconds:0} s and its process tree was killed.") { TimedOut = true };
        }

        if (result.OutputExceeded)
        {
            throw new HyperVCommandException($"'{executable}' wrote more than {_limits.MaxOutputChars} characters and its process tree was killed.") { OutputExceeded = true };
        }

        return new HyperVCommandResult(result.ExitCode, result.StandardOutput, result.StandardError);
    }

    private Process StartProcess(ProcessStartInfo startInfo)
    {
        try
        {
            return Process.Start(startInfo) ?? throw new HyperVCommandException($"Could not start '{executable}'.");
        }
        catch (Win32Exception ex)
        {
            throw new HyperVCommandException($"Could not start '{executable}': {ex.Message}", ex);
        }
    }
}
