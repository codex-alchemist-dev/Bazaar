using System.Diagnostics;
using Bazaar.Server.Processes;

namespace Bazaar.Server.CompanyBuild;

/// <summary>
/// Runs one external build program with an argument list, never through a shell, so a company id or path cannot inject commands.
/// A non-zero exit throws with the tail of stderr, which the runner reports and retries. Every run goes through
/// <see cref="BoundedProcess"/>: a run past its time limit or output cap is killed with its tree and throws (docs/design/16,
/// "Bounded host commands").
/// </summary>
public static class ProcessRunner
{
    /// <summary>Two hours and 16 Mi characters: a packaging or publish build is long, but one still running past this is hung.</summary>
    internal static BoundedProcessOptions DefaultLimits { get; } = new(TimeSpan.FromHours(2), 16 * 1024 * 1024);

    /// <exception cref="InvalidOperationException">The process could not start, passed its limit, or exited with a non-zero code.</exception>
    public static Task RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        CancellationToken cancellationToken) =>
        RunBoundedAsync(fileName, arguments, workingDirectory, DefaultLimits, cancellationToken);

    /// <summary>The same run with explicit limits (the tests use short ones).</summary>
    /// <exception cref="InvalidOperationException">The process could not start, passed its limit, or exited with a non-zero code.</exception>
    public static async Task RunBoundedAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        BoundedProcessOptions limits,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(arguments);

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
            ?? throw new InvalidOperationException($"{fileName} could not be started.");
        var result = await BoundedProcess.RunAsync(process, limits, cancellationToken).ConfigureAwait(false);
        var name = Path.GetFileName(fileName);
        if (result.TimedOut)
        {
            throw new InvalidOperationException($"{name} passed its {limits.Timeout.TotalMinutes.ToString("0", System.Globalization.CultureInfo.InvariantCulture)} minute limit and was stopped.");
        }

        if (result.OutputExceeded)
        {
            throw new InvalidOperationException($"{name} wrote more output than its limit and was stopped.");
        }

        if (result.ExitCode != 0)
        {
            var errorText = result.StandardError.Trim();
            var tail = errorText.Length <= 500 ? errorText : errorText[^500..];
            throw new InvalidOperationException($"{name} exited with code {result.ExitCode}: {tail}");
        }
    }
}
