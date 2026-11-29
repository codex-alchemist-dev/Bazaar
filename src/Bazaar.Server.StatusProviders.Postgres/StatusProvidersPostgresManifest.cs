namespace Bazaar.Server.StatusProviders.Postgres;

/// <summary>
/// The provider this project declares for the StatusProviders module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral StatusProviders port and is composed by the host with <c>AddBazaarStatusProvidersPostgres</c>.
/// </summary>
public static class StatusProvidersPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "status-providers-postgres";
}
