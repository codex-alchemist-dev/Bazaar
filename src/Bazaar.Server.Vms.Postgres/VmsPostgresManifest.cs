namespace Bazaar.Server.Vms.Postgres;

/// <summary>
/// The provider this project declares for the Vms module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral Vms port and is composed by the host with <c>AddBazaarVmsPostgres</c>.
/// </summary>
public static class VmsPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "vms-postgres";
}
