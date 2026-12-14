using System.Diagnostics;
using System.Text;
using Bazaar.Server.Processes;

namespace Bazaar.Server.DataVolume.Windows;

/// <summary>
/// Runs the few Windows system tools the volume unit needs. The tool is resolved to its absolute path under System32, so a
/// planted executable on PATH or in the current directory is never launched, and only allow-listed names run.
/// </summary>
internal sealed class ProcessCommandRunner : ICommandRunner
{
    private static readonly Dictionary<string, string> _tools = new(StringComparer.OrdinalIgnoreCase)
    {
        [SystemTools.PowerShell] = Path.Combine("WindowsPowerShell", "v1.0", "powershell.exe"),
        [SystemTools.Diskpart] = "diskpart.exe",
        [SystemTools.Icacls] = "icacls.exe",
        [SystemTools.Mountvol] = "mountvol.exe",
    };

    /// <summary>
    /// The limits of one system tool run (weekly audit 2026-12-14, W7; docs/design/16 "Bounded host commands"): diskpart, icacls, mountvol and PowerShell
    /// finish in minutes; past fifteen minutes, or over 4 Mi characters on one stream, the tree is killed. A killed tool returns exit code -1 with no
    /// stdout, so no caller parses a cut listing.
    /// </summary>
    public static readonly BoundedProcessOptions DefaultLimits = new(TimeSpan.FromMinutes(15), 4 * 1024 * 1024);

    private readonly BoundedProcessOptions _limits;

    public ProcessCommandRunner()
        : this(DefaultLimits)
    {
    }

    internal ProcessCommandRunner(BoundedProcessOptions limits)
    {
        _limits = limits.Validated();
    }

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
        if (result.TimedOut)
            return new CommandResult(-1, string.Empty, $"{command.Tool} passed its {_limits.Timeout} limit and was killed.");
        if (result.OutputExceeded)
            return new CommandResult(-1, string.Empty, $"{command.Tool} wrote more than {_limits.MaxOutputChars} characters to one stream and was killed.");
        return new CommandResult(result.ExitCode, result.StandardOutput, result.StandardError);
    }
}

/// <summary>The allow-listed system tools.</summary>
internal static class SystemTools
{
    public const string PowerShell = "powershell.exe";
    public const string Diskpart = "diskpart.exe";
    public const string Icacls = "icacls.exe";
    public const string Mountvol = "mountvol.exe";
}
