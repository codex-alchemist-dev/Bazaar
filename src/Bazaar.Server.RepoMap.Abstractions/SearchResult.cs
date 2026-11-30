namespace Bazaar.Server.RepoMap;

/// <summary>One matching line.</summary>
/// <param name="Path">Worktree-relative path with forward slashes.</param>
/// <param name="Line">1-based line number.</param>
/// <param name="Text">The line, with control characters replaced and length capped. Data only.</param>
/// <param name="IsContext">True for a context line around a match, false for a match itself.</param>
public sealed record SearchMatch(string Path, int Line, string Text, bool IsContext = false);

/// <summary>A file that matched and how many lines matched in it.</summary>
public sealed record SearchFileCount(string Path, int Count);

/// <summary>The matches of one search.</summary>
/// <param name="Matches">Matches in ripgrep order.</param>
/// <param name="Truncated">True when more matches existed than <see cref="SearchRequest.MaxResults"/> or the output cap cut the list short.</param>
/// <param name="Files">Per-file counts for <see cref="SearchOutputMode.Files"/> and <see cref="SearchOutputMode.Count"/>; empty for matches.</param>
public sealed record SearchResult(IReadOnlyList<SearchMatch> Matches, bool Truncated)
{
    /// <summary>Per-file match counts, sorted by path.</summary>
    public IReadOnlyList<SearchFileCount> Files { get; init; } = [];
}
