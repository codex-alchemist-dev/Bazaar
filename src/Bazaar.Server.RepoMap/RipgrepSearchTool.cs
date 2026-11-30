namespace Bazaar.Server.RepoMap;

/// <summary>
/// Runs ripgrep through <see cref="IRepoWorkspace"/>. The pattern and glob each reach ripgrep as one argument, never through a shell.
/// Output is parsed with NUL path separators and treated as data. Paths under bin, obj and .git are dropped.
/// </summary>
public sealed class RipgrepSearchTool : ISearchTool
{
    /// <summary>Largest accepted <see cref="SearchRequest.MaxResults"/>.</summary>
    public const int MaxResultsLimit = 1000;

    /// <summary>Longest accepted pattern, in characters.</summary>
    public const int MaxPatternLength = 256;

    /// <summary>Longest accepted glob, in characters.</summary>
    public const int MaxGlobLength = 256;

    /// <summary>Most lines of context accepted around a match.</summary>
    public const int MaxContext = 5;

    /// <summary>Longest match text returned, in characters.</summary>
    public const int MaxLineLength = 500;

    /// <summary>Output cap for one search, in bytes.</summary>
    public const int MaxOutputBytes = 1024 * 1024;

    private static readonly TimeSpan _searchTimeout = TimeSpan.FromSeconds(30);

    private readonly IRepoWorkspace _workspace;

    /// <summary>Creates the tool over a worktree.</summary>
    public RipgrepSearchTool(IRepoWorkspace workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        _workspace = workspace;
    }

    /// <inheritdoc />
    public async Task<SearchResult> SearchAsync(SearchRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidatePattern(request.Pattern);
        if (request.MaxResults < 1 || request.MaxResults > MaxResultsLimit)
        {
            throw new ArgumentOutOfRangeException(nameof(request), $"MaxResults must be from 1 to {MaxResultsLimit}.");
        }

        if (request.Context is < 0 or > MaxContext)
        {
            throw new ArgumentOutOfRangeException(nameof(request), $"Context must be from 0 to {MaxContext}.");
        }

        if (request.Offset < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Offset cannot be negative.");
        }

        var countMode = request.Mode != SearchOutputMode.Matches;
        var argv = new List<string> { "rg", "--no-config", "--line-number", "--no-heading", "--with-filename", "--null", "--color=never", "--max-columns=500", "--max-columns-preview" };
        if (request.Glob is not null)
        {
            ValidateGlob(request.Glob);
            argv.Add("--glob=" + request.Glob);
        }

        // User globs come before the exclusions so a later exclusion wins over a user glob that would re-include bin, obj or .git.
        argv.Add("--glob=!**/.git/**");
        argv.Add("--glob=!**/bin/**");
        argv.Add("--glob=!**/obj/**");
        if (request.CaseInsensitive)
        {
            argv.Add("--ignore-case");
        }

        if (request.Literal)
        {
            argv.Add("--fixed-strings");
        }

        if (countMode)
        {
            argv.Add("--count");
        }
        else if (request.Context > 0)
        {
            argv.Add("--context=" + request.Context);
        }

        argv.Add("--regexp=" + request.Pattern);
        argv.Add("--");
        argv.Add(".");

        var output = await _workspace.RunAsync(argv, _searchTimeout, MaxOutputBytes, ct);
        if (output.TimedOut)
        {
            throw new RepoToolException("Search timed out.");
        }

        if (output.ExitCode == 2 && output.Stdout.Length == 0)
        {
            // ripgrep exits 2 with no output for a pattern it cannot compile. The message is fixed text and never echoes the pattern.
            throw new SearchRequestException("The pattern is not a valid regular expression (ripgrep syntax). Escape special characters with a backslash, or set literal to true to search for plain text.");
        }

        if (output.ExitCode is not (0 or 1 or 2))
        {
            throw new RepoToolException($"Search failed with exit code {output.ExitCode}.");
        }

        var truncated = output.OutputTruncated;
        var text = output.Stdout;
        if (truncated)
        {
            // The cap can cut a line in half. Keep only complete lines.
            var lastNewline = text.LastIndexOf('\n');
            text = lastNewline >= 0 ? text[..(lastNewline + 1)] : string.Empty;
        }

        if (countMode)
        {
            var counts = new List<SearchFileCount>();
            foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var count = ParseCount(line.TrimEnd('\r'));
                if (count is not null)
                {
                    counts.Add(count);
                }
            }

            counts.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
            var page = counts.Skip(request.Offset).ToList();
            if (page.Count > request.MaxResults)
            {
                truncated = true;
                page = page.Take(request.MaxResults).ToList();
            }

            return new SearchResult([], truncated) { Files = page };
        }

        var matches = new List<SearchMatch>();
        var skipped = 0;
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var match = Parse(line.TrimEnd('\r'));
            if (match is null)
            {
                continue;
            }

            if (skipped < request.Offset)
            {
                if (!match.IsContext)
                {
                    skipped++;
                }

                continue;
            }

            if (matches.Count == request.MaxResults)
            {
                truncated = true;
                break;
            }

            matches.Add(match);
        }

        return new SearchResult(matches, truncated);
    }

    /// <summary>Parses one "path NUL line:text" record. Returns null for anything malformed, unsafe or excluded.</summary>
    private static SearchMatch? Parse(string record)
    {
        var nul = record.IndexOf('\0');
        if (nul <= 0)
        {
            return null;
        }

        var path = RepoMapRules.Normalize(record[..nul]);
        var rest = record[(nul + 1)..];
        var separator = rest.AsSpan().IndexOfAny(':', '-');
        if (separator <= 0 || !int.TryParse(rest.AsSpan(0, separator), out var lineNumber) || lineNumber < 1)
        {
            return null;
        }

        var isContext = rest[separator] == '-';
        var colon = separator;

        if (!RepoMapRules.IsSafeRelative(path) || RepoMapRules.IsExcluded(path))
        {
            return null;
        }

        return new SearchMatch(path, lineNumber, RepoMapRules.Printable(rest[(colon + 1)..], MaxLineLength), isContext);
    }

    /// <summary>Parses one "path NUL count" record from <c>--count</c>.</summary>
    private static SearchFileCount? ParseCount(string record)
    {
        var nul = record.IndexOf('\0');
        if (nul <= 0 || !int.TryParse(record.AsSpan(nul + 1), out var count) || count < 1)
        {
            return null;
        }

        var path = RepoMapRules.Normalize(record[..nul]);
        return !RepoMapRules.IsSafeRelative(path) || RepoMapRules.IsExcluded(path) ? null : new SearchFileCount(path, count);
    }

    private static void ValidatePattern(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern) || pattern.Length > MaxPatternLength)
        {
            throw new ArgumentException($"Pattern must be 1 to {MaxPatternLength} characters.", nameof(pattern));
        }

        if (pattern.Any(c => c is '\0' or '\n' or '\r'))
        {
            throw new ArgumentException("Pattern must not contain line breaks or NUL.", nameof(pattern));
        }
    }

    private static void ValidateGlob(string glob)
    {
        if (glob.Length == 0 || glob.Length > MaxGlobLength)
        {
            throw new ArgumentException($"Glob must be 1 to {MaxGlobLength} characters.", nameof(glob));
        }

        if (glob[0] is '/' or '!' || glob.Contains('\0') || glob.Contains('\n') || glob.Contains('\r'))
        {
            throw new ArgumentException("Glob must be relative, must not start with '!', and must not contain line breaks or NUL.", nameof(glob));
        }

        foreach (var segment in glob.Split('/'))
        {
            if (segment == "..")
            {
                throw new ArgumentException("Glob must not contain a '..' segment.", nameof(glob));
            }
        }
    }
}
