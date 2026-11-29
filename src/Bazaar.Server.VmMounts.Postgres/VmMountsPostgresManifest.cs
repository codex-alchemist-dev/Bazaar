namespace Bazaar.Server.VmMounts.Postgres;

/// <summary>
/// The provider this project declares for the VmMounts module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral VmMounts port and is composed by the host with <c>AddBazaarVmMountsPostgres</c>.
/// </summary>
public static class VmMountsPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "vm-mounts-postgres";
}
