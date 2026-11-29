namespace Bazaar.Server.Mentions.Postgres;

/// <summary>
/// The provider this project declares for the Mentions module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral Mentions port and is composed by the host with <c>AddBazaarMentionsPostgres</c>.
/// </summary>
public static class MentionsPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "mentions-postgres";
}
