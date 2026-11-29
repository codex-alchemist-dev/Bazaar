namespace Bazaar.Server.OpsPorts.Postgres;

/// <summary>
/// The provider this project declares for the OpsPorts module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral OpsPorts port and is composed by the host with <c>AddBazaarOpsPortsPostgres</c>.
/// </summary>
public static class OpsPortsPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "ops-ports-postgres";
}
