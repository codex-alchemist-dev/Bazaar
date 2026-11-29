namespace Bazaar.Server.Souls.Postgres;

/// <summary>
/// The provider this project declares for the Souls module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral Souls port and is composed by the host with <c>AddBazaarSoulsPostgres</c>.
/// </summary>
public static class SoulsPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "souls-postgres";
}
