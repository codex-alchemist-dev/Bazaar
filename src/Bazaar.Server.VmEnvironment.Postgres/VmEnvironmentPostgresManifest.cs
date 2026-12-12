namespace Bazaar.Server.VmEnvironment.Postgres;

/// <summary>
/// The provider this project declares for the VmEnvironment module (module manifest rule, section F). It supplies the Postgres wait list behind
/// <c>IEnvironmentWaitlistStore</c> and is composed by the host with <c>AddBazaarVmEnvironmentPostgres</c>.
/// </summary>
public static class VmEnvironmentPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "vm-environment-postgres";
}
