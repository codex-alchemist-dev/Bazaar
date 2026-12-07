using System.ComponentModel;
using System.Diagnostics;
using Bazaar.Server.Processes;

namespace Bazaar.Server.Vms.WindowsSandbox.WsbCli;

/// <summary>Runs <c>wsb.exe</c> with <see cref="Process"/>. Arguments go through <see cref="ProcessStartInfo.ArgumentList"/>, so nothing is shell-parsed.</summary>
public sealed class ProcessWsbCommandRunner(string executable = "wsb.exe", BoundedProcessOptions? limits = null) : IWsbCommandRunner
{
    /// <summary>The default limits (setting <c>Bazaar:Vms:WindowsSandbox:CommandTimeout</c>): 5 minutes and 4 Mi characters per stream.</summary>
    public static BoundedProcessOptions DefaultLimits { get; } = new(TimeSpan.FromMinutes(5), MaxCapturedChars);

    private readonly BoundedProcessOptions _limits = (limits ?? DefaultLimits).Validated();

    /// <inheritdoc />
    public async Task<WsbCommandResult> RunAsync(IReadOnlyList<string> arguments, CancellationToken ct)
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
            throw new WindowsSandboxCliException($"'{executable}' timed out after {_limits.Timeout.TotalSeconds:0} s and its process tree was killed.") { TimedOut = true };
        }

        if (result.OutputExceeded)
        {
            throw new WindowsSandboxCliException($"'{executable}' wrote more than {_limits.MaxOutputChars} characters and its process tree was killed.") { OutputExceeded = true };
        }

        return new WsbCommandResult(result.ExitCode, result.StandardOutput, result.StandardError);
    }

    /// <summary>Most characters kept from each of stdout and stderr; more than this kills the call (a caller that parses the output must not see it cut).</summary>
    public const int MaxCapturedChars = 4 * 1024 * 1024;

    private Process StartProcess(ProcessStartInfo startInfo)
    {
        try
        {
            return Process.Start(startInfo) ?? throw new WindowsSandboxCliException($"Could not start '{executable}'.");
        }
        catch (Win32Exception ex)
        {
            throw new WindowsSandboxCliException($"Could not start '{executable}': {ex.Message}", ex);
        }
    }
}
