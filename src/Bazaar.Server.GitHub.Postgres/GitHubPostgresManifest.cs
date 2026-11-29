namespace Bazaar.Server.GitHub.Postgres;

/// <summary>
/// The provider this project declares for the GitHub module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral GitHub port and is composed by the host with <c>AddBazaarGitHubPostgres</c>.
/// </summary>
public static class GitHubPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "git-hub-postgres";
}
