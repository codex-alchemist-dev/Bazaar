namespace Bazaar.Server.Skimmer.Postgres;

/// <summary>
/// The provider this project declares for the Skimmer module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral Skimmer port and is composed by the host with <c>AddBazaarSkimmerPostgres</c>.
/// </summary>
public static class SkimmerPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "skimmer-postgres";
}
