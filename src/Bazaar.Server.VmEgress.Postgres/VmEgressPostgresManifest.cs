namespace Bazaar.Server.VmEgress.Postgres;

/// <summary>
/// The provider this project declares for the VmEgress module (module manifest rule, section F). It supplies the durable allowlist
/// and kill-switch store behind the neutral <c>IEgressAllowlistStore</c> port, and is composed by the host with <c>AddBazaarVmEgressPostgres</c>.
/// </summary>
public static class VmEgressPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "vm-egress-postgres";
}
