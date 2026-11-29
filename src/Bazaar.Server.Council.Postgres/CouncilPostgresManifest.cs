namespace Bazaar.Server.Council.Postgres;

/// <summary>
/// The provider this project declares for the Council module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral Council port and is composed by the host with <c>AddBazaarCouncilPostgres</c>.
/// </summary>
public static class CouncilPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "council-postgres";
}
