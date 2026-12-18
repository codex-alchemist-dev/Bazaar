namespace Bazaar.Server.Agents.Turns.Freehand;

/// <summary>
/// The tool offer of the <c>freehand</c> profile (doc 17 "Freehand profile", item 2). The file and git-read tools the shell replaces are not
/// offered; everything else the allowlist names is. This narrows the offer only: grants and the dispatcher's policy are unchanged.
/// </summary>
public static class FreehandToolOffer
{
    /// <summary>Tools the shell does better on the same worktree.</summary>
    public static readonly IReadOnlySet<string> NotOffered = new HashSet<string>(StringComparer.Ordinal)
    {
        "read", "list", "glob", "search", "edit", "patch", "repo_map", "git_diff", "git_commit",
    };

    private static readonly string[] _contextTools = ["context.read", "context.replace"];

    public static IReadOnlyList<string> Filter(IReadOnlyList<string> allowlist) =>
        [.. allowlist.Where(name => !NotOffered.Contains(name))];

    /// <summary>The allowlist plus <c>context.read</c> and <c>context.replace</c> when it lacks them.</summary>
    public static IReadOnlyList<string> WithContextTools(IReadOnlyList<string> allowlist) =>
        [.. allowlist, .. _contextTools.Where(n => !allowlist.Contains(n, StringComparer.Ordinal))];

    public static bool OffersContextTools(IReadOnlyList<string> offered) =>
        offered.Contains("context.read", StringComparer.Ordinal) && offered.Contains("context.replace", StringComparer.Ordinal);
}
