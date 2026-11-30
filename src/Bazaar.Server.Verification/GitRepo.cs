using Bazaar.Server.Coding.Checks;

namespace Bazaar.Server.Verification;

public sealed record GitChange(char Status, string Path);

public sealed record AddedLine(string Path, string Text);

/// <summary>Thin git CLI wrapper used by the gate. Every call goes through <see cref="IProcessRunner"/>.</summary>
public sealed class GitRepo(IProcessRunner runner, string directory, IReadOnlyDictionary<string, string>? environment = null)
{
    private static readonly TimeSpan _gitTimeout = TimeSpan.FromMinutes(5);

    public async Task<string> RunAsync(params string[] args)
    {
        var result = await runner.RunAsync("git", args, directory, _gitTimeout, environment);
        if (result.TimedOut || result.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {string.Join(' ', args)} failed in {directory}: {result.Output}");
        }

        return result.Output;
    }

    /// <summary>Fetches one ref or commit from origin so a pull request head that no branch names is present. A failure is ignored: checkout reports the real problem.</summary>
    public async Task TryFetchAsync(string gitRef) =>
        await runner.RunAsync("git", ["fetch", "--quiet", "origin", gitRef], directory, _gitTimeout, environment);

    public async Task<IReadOnlyList<GitChange>> ChangedFilesAsync(string baseRef, string headRef)
    {
        var output = await RunAsync("diff", "--name-status", "--no-renames", baseRef, headRef);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Split('\t', 2))
            .Where(p => p.Length == 2)
            .Select(p => new GitChange(p[0][0], p[1]))
            .ToList();
    }

    public async Task<IReadOnlyList<AddedLine>> AddedLinesAsync(string baseRef, string headRef)
    {
        var output = await RunAsync("diff", "-U0", "--no-renames", baseRef, headRef);
        var lines = new List<AddedLine>();
        var path = "";
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("+++ ", StringComparison.Ordinal))
            {
                path = line.StartsWith("+++ b/", StringComparison.Ordinal) ? line[6..] : "";
            }
            else if (line.StartsWith('+') && path.Length > 0)
            {
                lines.Add(new AddedLine(path, line[1..]));
            }
        }

        return lines;
    }

    public async Task<IReadOnlyList<string>> ListFilesAsync(string gitRef)
    {
        var output = await RunAsync("ls-tree", "-r", "--name-only", gitRef);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public Task<string> ShowAsync(string gitRef, string path) => RunAsync("show", $"{gitRef}:{path}");

    private const int _maxTextBytes = 1_000_000;

    /// <summary>
    /// The changed files the rule checks inspect, with their text before and after. Only C#, F#, VB and files under a <c>tests</c> folder are
    /// read; others come back with no text. Text over 1 MB is treated as absent. Reads go through git at the two commits, never the worktree.
    /// </summary>
    public async Task<IReadOnlyList<ChangedFile>> ReadChangedFilesAsync(IReadOnlyList<GitChange> changes, string baseRef, string headRef)
    {
        var files = new List<ChangedFile>(changes.Count);
        foreach (var change in changes)
        {
            var kind = change.Status switch { 'A' => ChangeKind.Added, 'D' => ChangeKind.Deleted, _ => ChangeKind.Modified };
            var inspected = change.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || change.Path.EndsWith(".fs", StringComparison.OrdinalIgnoreCase)
                || change.Path.EndsWith(".vb", StringComparison.OrdinalIgnoreCase) || change.Path.Split('/').SkipLast(1).Contains("tests", StringComparer.Ordinal);
            string? oldText = null;
            string? newText = null;
            if (inspected)
            {
                if (kind != ChangeKind.Added)
                {
                    oldText = Cap(await ShowAsync(baseRef, change.Path));
                }

                if (kind != ChangeKind.Deleted)
                {
                    newText = Cap(await ShowAsync(headRef, change.Path));
                }
            }

            files.Add(new ChangedFile(change.Path, kind, oldText, newText));
        }

        return files;
    }

    private static string? Cap(string text) => text.Length > _maxTextBytes ? null : text;
}
