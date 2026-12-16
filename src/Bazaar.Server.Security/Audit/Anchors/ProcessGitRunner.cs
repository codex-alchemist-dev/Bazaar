using System.Diagnostics;
using Bazaar.Server.Processes;

namespace Bazaar.Server.Security.Audit.Anchors;

/// <summary>
/// Runs the system <c>git</c> executable. Credentials come from the environment or from the remote's own configuration
/// (a credential helper, an SSH agent). This class never reads or writes a secret. Prompts are disabled, so a missing
/// credential fails the push instead of waiting for input. Every run is bounded (weekly audit 2026-12-14, W7): past
/// <see cref="DefaultLimits"/> the tree is killed and the result is a failure with no output.
/// </summary>
public sealed class ProcessGitRunner : IGitRunner
{
    /// <summary>A push or a fetch of an anchor remote: ten minutes and 4 Mi characters per stream.</summary>
    public static readonly BoundedProcessOptions DefaultLimits = new(TimeSpan.FromMinutes(10), 4 * 1024 * 1024);

    private readonly BoundedProcessOptions _limits;

    public ProcessGitRunner()
        : this(DefaultLimits)
    {
    }

    internal ProcessGitRunner(BoundedProcessOptions limits)
    {
        _limits = limits.Validated();
    }

    /// <inheritdoc />
    public async Task<GitResult> RunAsync(string workingDirectory, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(workingDirectory);
        ArgumentNullException.ThrowIfNull(arguments);

        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        info.Environment["GIT_TERMINAL_PROMPT"] = "0";

        using var process = Process.Start(info) ?? throw new InvalidOperationException("The git executable could not be started.");
        // Stderr is drained by the bounded run and never returned, because it can echo remote URLs.
        var result = await BoundedProcess.RunAsync(process, _limits, ct).ConfigureAwait(false);
        if (result.TimedOut || result.OutputExceeded)
        {
            // A killed git returns a failure with no text, so no caller parses a cut listing.
            return new GitResult(-1, string.Empty);
        }

        return new GitResult(result.ExitCode, result.StandardOutput);
    }
}
