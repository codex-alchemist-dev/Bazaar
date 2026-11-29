namespace Bazaar.Server.Community.GitHub.Bridge;

/// <summary>
/// The operator's allowlist of community repositories (doc 21 <c>github.community_repo_allowlist</c>), bound from
/// <c>Bazaar:Community:GitHub:Installations</c>. Repos not covered here are never written to.
/// </summary>
public sealed class CommunityInstallationOptions
{
    public const string SectionName = "Bazaar:Community:GitHub:Installations";

    public List<CommunityInstallationEntry> Entries { get; set; } = [];
}

/// <summary>One allowlist entry. <see cref="Repo"/> is a repository name or <c>*</c> (every repo of that owner, an explicit opt-in).</summary>
public sealed class CommunityInstallationEntry
{
    public string Owner { get; set; } = "";

    public string Repo { get; set; } = "";

    public long InstallationId { get; set; }

    /// <summary>The repository id returned for a match. For a <c>*</c> entry it is returned for every repo of the owner as configured.</summary>
    public long RepositoryId { get; set; }
}
