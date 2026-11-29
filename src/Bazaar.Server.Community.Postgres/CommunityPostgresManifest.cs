namespace Bazaar.Server.Community.Postgres;

/// <summary>
/// The provider this project declares for the Community module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral Community port and is composed by the host with <c>AddBazaarCommunityPostgres</c>.
/// </summary>
public static class CommunityPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "community-postgres";
}
