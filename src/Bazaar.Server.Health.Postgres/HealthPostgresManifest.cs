namespace Bazaar.Server.Health.Postgres;

/// <summary>
/// The provider this project declares for the Health module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral Health port and is composed by the host with <c>AddBazaarHealthPostgres</c>.
/// </summary>
public static class HealthPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "health-postgres";
}
