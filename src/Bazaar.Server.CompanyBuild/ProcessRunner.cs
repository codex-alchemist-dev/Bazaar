using System.Diagnostics;
using Bazaar.Server.Processes;

namespace Bazaar.Server.CompanyBuild;

/// <summary>
/// Runs one external build program with an argument list, never through a shell, so a company id or path cannot inject commands.
/// Every run has a time limit, a capped capture and a kill of the whole process tree (weekly audit 2026-12-14, W7; docs/design/16 "Bounded
/// host commands"): a build tool that hangs cannot hold its caller forever, and one that floods output cannot fill memory. A timeout or an
/// over-long stream throws <see cref="CompanyBuildProcessException"/>; a non-zero exit throws with the tail of stderr, which the runner reports and retries.
/// </summary>
public static class ProcessRunner
{
    /// <exception cref="CompanyBuildProcessException">The process could not start, passed its time limit, wrote over the output cap, or exited with a non-zero code.</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled; the process tree is killed first.</exception>
    public static async Task RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        BoundedProcessOptions limits,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(limits);

        var start = new ProcessStartInfo(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            start.WorkingDirectory = workingDirectory;
        }

        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)
            ?? throw new CompanyBuildProcessException($"{fileName} could not be started.");

        var result = await BoundedProcess.RunAsync(process, limits, cancellationToken).ConfigureAwait(false);
        var name = Path.GetFileName(fileName);
        if (result.TimedOut)
        {
            throw new CompanyBuildProcessException($"{name} passed its {limits.Timeout} limit and was killed.", timedOut: true);
        }

        if (result.OutputExceeded)
        {
            throw new CompanyBuildProcessException($"{name} wrote more than {limits.MaxOutputChars} characters to one stream and was killed.", outputExceeded: true);
        }

        if (result.ExitCode != 0)
        {
            var errorText = result.StandardError.Trim();
            var tail = errorText.Length <= 500 ? errorText : errorText[^500..];
            throw new CompanyBuildProcessException($"{name} exited with code {result.ExitCode}: {tail}");
        }
    }
}

/// <summary>A company build child process failed. The reason is typed so a caller can tell a time or output limit from a build error.</summary>
/// <param name="message">What failed, with the tail of stderr when the process exited with an error.</param>
/// <param name="timedOut">The process passed its time limit and its tree was killed.</param>
/// <param name="outputExceeded">A stream passed its output cap and the tree was killed; the captured text is not reported.</param>
public sealed class CompanyBuildProcessException(string message, bool timedOut = false, bool outputExceeded = false) : InvalidOperationException(message)
{
    /// <summary>The process passed its time limit.</summary>
    public bool TimedOut { get; } = timedOut;

    /// <summary>The process wrote more than its output cap to one stream.</summary>
    public bool OutputExceeded { get; } = outputExceeded;
}
