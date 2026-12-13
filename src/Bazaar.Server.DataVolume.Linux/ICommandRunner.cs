using System.Diagnostics;
using Bazaar.Server.Processes;

namespace Bazaar.Server.DataVolume.Linux;

/// <summary>The outcome of one command. A non-zero exit code is a result, not an exception.</summary>
internal sealed record CommandResult(int ExitCode, string StandardOutput, string StandardError);

/// <summary>
/// A command that passed its time limit or wrote more than its output cap, and was killed with its process tree (docs/design/16,
/// "Bounded host commands"). Its output is never returned, because a cut listing must not be parsed.
/// </summary>
internal sealed class CommandLimitExceededException(string fileName, bool timedOut, TimeSpan timeout)
    : InvalidOperationException(timedOut
        ? $"'{fileName}' passed its {timeout.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)} second limit and was stopped."
        : $"'{fileName}' wrote more output than its limit and was stopped.")
{
    /// <summary>True when the time limit fired; false when the output cap did.</summary>
    public bool TimedOut { get; } = timedOut;
}

/// <summary>
/// Runs an external program with an argv list (never a shell string) and optional stdin bytes. The operator's only way to
/// reach <c>cryptsetup</c>, <c>mount</c> and the rest, so tests record the exact arguments.
/// </summary>
internal interface ICommandRunner
{
    ValueTask<CommandResult> RunAsync(string fileName, IReadOnlyList<string> arguments, ReadOnlyMemory<byte> standardInput, CancellationToken cancellationToken);
}

/// <summary>
/// The production runner. Every run goes through <see cref="BoundedProcess"/>: a time limit and an output cap, and the whole tree is
/// killed when either is passed. The volume key reaches stdin as bytes and is closed after the write.
/// </summary>
internal sealed class ProcessCommandRunner(BoundedProcessOptions? limits = null) : ICommandRunner
{
    /// <summary>Ten minutes and 1 Mi characters: cryptsetup and mkfs print a few lines, so the limit only stops a hung or runaway tool.</summary>
    internal static BoundedProcessOptions DefaultLimits { get; } = new(TimeSpan.FromMinutes(10), 1024 * 1024);

    private readonly BoundedProcessOptions _limits = limits ?? DefaultLimits;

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
        var result = await BoundedProcess.RunAsync(process, _limits, standardInput, cancellationToken).ConfigureAwait(false);
        if (result.TimedOut || result.OutputExceeded)
            throw new CommandLimitExceededException(fileName, result.TimedOut, _limits.Timeout);

        return new CommandResult(result.ExitCode, result.StandardOutput, result.StandardError);
    }
}
