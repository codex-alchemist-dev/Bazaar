using System.Diagnostics;
using Bazaar.Server.Processes;

namespace Bazaar.Server.DataVolume.Linux;

/// <summary>The outcome of one command. A non-zero exit code is a result, not an exception.</summary>
internal sealed record CommandResult(int ExitCode, string StandardOutput, string StandardError);

/// <summary>
/// Runs an external program with an argv list (never a shell string) and optional stdin bytes. The operator's only way to
/// reach <c>cryptsetup</c>, <c>mount</c> and the rest, so tests record the exact arguments.
/// </summary>
internal interface ICommandRunner
{
    ValueTask<CommandResult> RunAsync(string fileName, IReadOnlyList<string> arguments, ReadOnlyMemory<byte> standardInput, CancellationToken cancellationToken);
}

internal sealed class ProcessCommandRunner : ICommandRunner
{
    /// <summary>
    /// The limits of one volume command (weekly audit 2026-12-14, W7; docs/design/16 "Bounded host commands"): cryptsetup, mount and the rest finish
    /// in minutes; past fifteen minutes, or over 4 Mi characters on one stream, the tree is killed. A killed command returns exit code -1 with no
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

    public async ValueTask<CommandResult> RunAsync(string fileName, IReadOnlyList<string> arguments, ReadOnlyMemory<byte> standardInput, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo(fileName)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);

        // Stable English messages for the few places that read stderr.
        info.Environment["LC_ALL"] = "C";

        using var process = new Process { StartInfo = info };
        process.Start();

        // Stdin carries the volume key. It is written once and closed, so cryptsetup sees end of input.
        var result = await BoundedProcess.RunAsync(process, _limits, standardInput, cancellationToken).ConfigureAwait(false);
        if (result.TimedOut)
            return new CommandResult(-1, string.Empty, $"{Path.GetFileName(fileName)} passed its {_limits.Timeout} limit and was killed.");
        if (result.OutputExceeded)
            return new CommandResult(-1, string.Empty, $"{Path.GetFileName(fileName)} wrote more than {_limits.MaxOutputChars} characters to one stream and was killed.");
        return new CommandResult(result.ExitCode, result.StandardOutput, result.StandardError);
    }
}
