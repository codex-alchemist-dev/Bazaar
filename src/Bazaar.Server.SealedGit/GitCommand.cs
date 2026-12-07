using System.Diagnostics;
using Bazaar.Server.Processes;

namespace Bazaar.Server.SealedGit;

/// <summary>Result of one git process.</summary>
/// <param name="ExitCode">Git's exit code, or -1 when git was killed for time or output (never a success).</param>
/// <param name="StandardOutput">Captured stdout.</param>
/// <param name="StandardError">Captured stderr.</param>
/// <param name="TimedOut">Git passed its time limit and its process tree was killed.</param>
/// <param name="OutputExceeded">Git wrote more than the output cap and its process tree was killed; the captured text is a prefix and must not be parsed.</param>
public sealed record GitResult(int ExitCode, string StandardOutput, string StandardError, bool TimedOut = false, bool OutputExceeded = false);

/// <summary>
/// A tiny git process runner for callbacks of <see cref="ISealedGitRepo.WithWorkingTreeAsync{T}"/>. Own copy on purpose: modules must not
/// reference Bazaar.Server, where the audit anchor's <c>IGitRunner</c> lives.
/// Hardening: every inherited <c>GIT_*</c> variable is removed first; system and global config are off; hooks are redirected to an empty
/// folder; fsmonitor, auto gc and detached gc are off. Callers must put <see cref="EndOfOptions"/> before any argument that comes from
/// outside (a ref name, a path) so a value that starts with <c>-</c> cannot become an option.
/// </summary>
public static class GitCommand
{
    /// <summary>The default limits of one git process: 10 minutes and 32 Mi characters per stream (<see cref="SealedGitOptions.CommandTimeout"/>, <see cref="SealedGitOptions.CommandOutputMaxChars"/>).</summary>
    public static BoundedProcessOptions DefaultLimits { get; } = new(TimeSpan.FromMinutes(10), 32 * 1024 * 1024);

    /// <summary>Put this before user-supplied revisions or paths, for example <c>["log", "--end-of-options", rev]</c>.</summary>
    public const string EndOfOptions = "--end-of-options";

    /// <summary>The null device of the host, for callers that do not hold a platform provider (the module itself passes <see cref="ISealedGitPlatform.NullDevice"/>).</summary>
    private static string DefaultNullDevice => OperatingSystem.IsWindows() ? "NUL" : "/dev/null";

    /// <summary>Returns <c>--</c> followed by the paths, for commands that take pathspecs.</summary>
    public static IReadOnlyList<string> PathSeparated(IEnumerable<string> paths) => ["--", .. paths];

    /// <param name="gitDir">The bare repo folder.</param>
    /// <param name="args">Git arguments (without <c>git</c>).</param>
    /// <param name="workTree">Optional work tree.</param>
    /// <param name="gitPath">Absolute path of the git executable (<see cref="SealedGitOptions.GitPath"/>); null resolves <c>git</c> on PATH.</param>
    /// <param name="cancellationToken">On cancellation the whole git process tree is killed before this returns.</param>
    /// <param name="limits">Time and output limits; null is <see cref="DefaultLimits"/>. A run past either is killed (process tree included) and returned as a failure (<see cref="GitResult.TimedOut"/>, <see cref="GitResult.OutputExceeded"/>).</param>
    public static Task<GitResult> RunAsync(string gitDir, IReadOnlyList<string> args, string? workTree = null, string? gitPath = null, BoundedProcessOptions? limits = null, CancellationToken cancellationToken = default)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(gitDir)) ?? Path.GetFullPath(gitDir);
        return RunWithHooksDirAsync(gitDir, args, workTree, gitPath, Path.Combine(parent, ".nohooks"), cancellationToken, limits: limits);
    }

    /// <summary>As <see cref="RunAsync"/>, with the empty hooks folder at <paramref name="noHooks"/> (used where the git dir's parent is a working tree). <paramref name="nullDevice"/> is the path git reads as the empty global config; null picks the host default.</summary>
    internal static async Task<GitResult> RunWithHooksDirAsync(string gitDir, IReadOnlyList<string> args, string? workTree, string? gitPath, string noHooks, CancellationToken cancellationToken, string? nullDevice = null, BoundedProcessOptions? limits = null)
    {
        Directory.CreateDirectory(noHooks);


        var psi = new ProcessStartInfo(gitPath ?? "git")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var key in psi.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            psi.Environment.Remove(key);
        }

        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("core.hooksPath=" + noHooks);
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("core.fsmonitor=false");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("gc.auto=0");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("gc.autoDetach=false");
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        psi.Environment["GIT_DIR"] = gitDir;
        psi.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        psi.Environment["GIT_CONFIG_GLOBAL"] = nullDevice ?? DefaultNullDevice;
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        if (workTree is not null)
        {
            psi.Environment["GIT_WORK_TREE"] = workTree;
            psi.WorkingDirectory = workTree;
        }

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("git did not start.");
        var result = await BoundedProcess.RunAsync(process, limits ?? DefaultLimits, cancellationToken).ConfigureAwait(false);
        return new GitResult(result.ExitCode, result.StandardOutput, result.StandardError, result.TimedOut, result.OutputExceeded);
    }
}
