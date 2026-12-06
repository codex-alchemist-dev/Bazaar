namespace Bazaar.Server.RepoMap;

/// <summary>A search over the worktree.</summary>
/// <param name="Pattern">A regular expression in ripgrep syntax. It reaches the process as one argument, never through a shell. Must be 1 to 256 characters with no line breaks or NUL.</param>
/// <param name="Glob">Optional file filter such as "*.cs". Relative, with no ".." segment and no leading "!". Null searches every file.</param>
/// <param name="MaxResults">Most matches returned, from 1 to 1000.</param>
/// <param name="CaseInsensitive">Ignores letter case when true.</param>
/// <param name="Mode">What to return: matching lines (default), the files that match with their counts, or counts only.</param>
/// <param name="Context">Lines of context before and after each match, 0 to 5. Only for <see cref="SearchOutputMode.Matches"/>.</param>
/// <param name="Offset">Matches to skip before the first one returned, for paging. 0 or more.</param>
/// <param name="Literal">Treats <paramref name="Pattern"/> as plain text, not a regular expression.</param>
public sealed record SearchRequest(
    string Pattern,
    string? Glob = null,
    int MaxResults = 100,
    bool CaseInsensitive = false,
    SearchOutputMode Mode = SearchOutputMode.Matches,
    int Context = 0,
    int Offset = 0,
    bool Literal = false);

/// <summary>What a search returns.</summary>
public enum SearchOutputMode
{
    /// <summary>The matching lines, with optional context.</summary>
    Matches,

    /// <summary>The files that contain a match, each with its match count.</summary>
    Files,

    /// <summary>Only the per-file counts.</summary>
    Count,
}
