using System.Globalization;
using System.Text.RegularExpressions;

namespace Bazaar.Server.GitHub.Ingress;

/// <summary>
/// Reads which PR a revert PR reverts (doc 21, merged-PR facts). GitHub's revert button gives the title <c>Revert "..."</c> and the body
/// <c>Reverts owner/repo#N</c>; <c>Reverts #N</c> names a PR of the same repository. A reference to another repository is ignored.
/// </summary>
public static partial class GitHubRevertReference
{
    /// <summary>The number of the reverted PR in <paramref name="repoFullName"/>, or null when the title or body is not a same-repository revert.</summary>
    public static int? Parse(string repoFullName, string? title, string? body)
    {
        ArgumentException.ThrowIfNullOrEmpty(repoFullName);
        if (title is null || body is null || !title.StartsWith("Revert \"", StringComparison.Ordinal))
            return null;

        foreach (Match m in ReversRegex().Matches(body))
        {
            var repo = m.Groups["repo"];
            if (repo.Success && !string.Equals(repo.Value, repoFullName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (int.TryParse(m.Groups["n"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0)
                return n;
        }

        return null;
    }

    [GeneratedRegex(@"\bReverts\s+(?:(?<repo>[A-Za-z0-9._-]+/[A-Za-z0-9._-]+))?#(?<n>[0-9]{1,9})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ReversRegex();
}
