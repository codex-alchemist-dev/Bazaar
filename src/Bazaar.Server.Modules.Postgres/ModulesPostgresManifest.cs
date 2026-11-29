namespace Bazaar.Server.Modules.Postgres;

/// <summary>
/// The provider this project declares for the Modules module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral Modules port and is composed by the host with <c>AddBazaarModulesPostgres</c>.
/// </summary>
public static class ModulesPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "modules-postgres";
}
