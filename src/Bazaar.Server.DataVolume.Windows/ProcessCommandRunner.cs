using System.Diagnostics;
using System.Text;
using Bazaar.Server.Processes;

namespace Bazaar.Server.DataVolume.Windows;

/// <summary>
/// Runs the few Windows system tools the volume unit needs. The tool is resolved to its absolute path under System32, so a
/// planted executable on PATH or in the current directory is never launched, and only allow-listed names run. Every run goes
/// through <see cref="BoundedProcess"/>: a time limit and an output cap, and the whole tree is killed when either is passed.
/// </summary>
internal sealed class ProcessCommandRunner(BoundedProcessOptions? limits = null) : ICommandRunner
{
    /// <summary>Ten minutes and 256 Ki characters: the BitLocker and diskpart scripts finish in seconds, so the limit only stops a hung tool.</summary>
    internal static BoundedProcessOptions DefaultLimits { get; } = new(TimeSpan.FromMinutes(10), 256 * 1024);

    private readonly BoundedProcessOptions _limits = limits ?? DefaultLimits;

    private static readonly Dictionary<string, string> _tools = new(StringComparer.OrdinalIgnoreCase)
    {
        [SystemTools.PowerShell] = Path.Combine("WindowsPowerShell", "v1.0", "powershell.exe"),
        [SystemTools.Diskpart] = "diskpart.exe",
        [SystemTools.Icacls] = "icacls.exe",
        [SystemTools.Mountvol] = "mountvol.exe",
    };

    public async ValueTask<CommandResult> RunAsync(CommandSpec command, CancellationToken cancellationToken)
    {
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
        var result = await BoundedProcess.RunAsync(process, _limits, cancellationToken, command.StandardInput).ConfigureAwait(false);
        if (result.TimedOut || result.OutputExceeded)
            throw new CommandLimitExceededException(command.Tool, result.TimedOut, _limits.Timeout);

        return new CommandResult(result.ExitCode, result.StandardOutput, result.StandardError);
    }
}

/// <summary>
/// A system tool that passed its time limit or wrote more than its output cap, and was killed with its process tree (docs/design/16,
/// "Bounded host commands"). Its output is never returned, because a cut listing must not be parsed.
/// </summary>
internal sealed class CommandLimitExceededException(string tool, bool timedOut, TimeSpan timeout)
    : InvalidOperationException(timedOut
        ? $"'{tool}' passed its {timeout.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)} second limit and was stopped."
        : $"'{tool}' wrote more output than its limit and was stopped.")
{
    /// <summary>True when the time limit fired; false when the output cap did.</summary>
    public bool TimedOut { get; } = timedOut;
}

/// <summary>The allow-listed system tools.</summary>
internal static class SystemTools
{
    public const string PowerShell = "powershell.exe";
    public const string Diskpart = "diskpart.exe";
    public const string Icacls = "icacls.exe";
    public const string Mountvol = "mountvol.exe";
}
