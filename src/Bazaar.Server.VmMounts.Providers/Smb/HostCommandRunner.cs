using System.Diagnostics;
using System.Text;
using Bazaar.Server.Processes;

namespace Bazaar.Server.VmMounts.Providers.Smb;

/// <summary>One process to run. Arguments are an argument list, never a shell string.</summary>
/// <param name="Tool">A tool name from the allow-list of <see cref="ProcessHostCommandRunner"/>.</param>
/// <param name="Arguments">The argument list.</param>
/// <param name="StandardInput">Text written to the process's stdin and then closed. Parameters of a constant script travel here.</param>
internal sealed record HostCommand(string Tool, IReadOnlyList<string> Arguments, string? StandardInput = null);

/// <param name="TimedOut">The run passed its time limit and its process tree was killed (exit code -1, never a success).</param>
/// <param name="OutputExceeded">The run wrote more than the output cap and its process tree was killed (exit code -1, never a success).</param>
internal sealed record HostCommandResult(int ExitCode, string StandardOutput, string StandardError, bool TimedOut = false, bool OutputExceeded = false)
{
    public bool Succeeded => ExitCode == 0 && !TimedOut && !OutputExceeded;
}

/// <summary>Launches an allow-listed system tool. The seam that keeps process launching out of every other class and lets tests run on Linux.</summary>
internal interface IHostCommandRunner
{
    ValueTask<HostCommandResult> RunAsync(HostCommand command, CancellationToken ct);
}

/// <summary>The allow-listed host tools.</summary>
internal static class HostTools
{
    public const string PowerShell = "powershell.exe";
}

/// <summary>
/// Runs <c>powershell.exe</c> for the SMB scripts. The tool is resolved to its absolute path under System32, so a planted executable on
/// PATH or in the current directory is never launched, and only allow-listed names run. Windows only: on any other OS it refuses.
/// </summary>
internal sealed class ProcessHostCommandRunner(BoundedProcessOptions? limits = null) : IHostCommandRunner
{
    /// <summary>The default limits (setting <c>Bazaar:VmMounts:Smb:CommandTimeout</c>): two minutes per script and 256 Ki characters per stream.</summary>
    public static BoundedProcessOptions DefaultLimits { get; } = new(TimeSpan.FromMinutes(2), 256 * 1024);

    private readonly BoundedProcessOptions _limits = (limits ?? DefaultLimits).Validated();

    private static readonly Dictionary<string, string> _tools = new(StringComparer.OrdinalIgnoreCase)
    {
        [HostTools.PowerShell] = Path.Combine("WindowsPowerShell", "v1.0", "powershell.exe"),
    };

    public async ValueTask<HostCommandResult> RunAsync(HostCommand command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The SMB scripts run on a Windows host only.");
        if (!_tools.TryGetValue(command.Tool, out var relative))
            throw new ArgumentException($"The tool '{command.Tool}' is not allowed.", nameof(command));

        var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), relative))
        {
            RedirectStandardInput = command.StandardInput is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in command.Arguments)
            info.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = info };
        process.Start();
        var result = await BoundedProcess.RunAsync(process, _limits, ct, command.StandardInput).ConfigureAwait(false);
        return new HostCommandResult(result.ExitCode, result.StandardOutput, result.StandardError, result.TimedOut, result.OutputExceeded);
    }
}
