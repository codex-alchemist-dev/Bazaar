using System.Text.RegularExpressions;

namespace Bazaar.Server.CodingWorkspace.GitHub;

/// <summary>
/// The GitHub owner and repository name rule: 1 to 100 characters from <c>[A-Za-z0-9._-]</c>. The neutral coding source never
/// holds this rule; it arrives through <see cref="ICodingRepoNameRules"/>.
/// </summary>
public sealed partial class GitHubCodingRepoNameRules : ICodingRepoNameRules
{
    /// <inheritdoc />
    public bool IsValidSegment(string? segment) => segment is not null && NamePattern().IsMatch(segment);

    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,100}\z", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();
}
