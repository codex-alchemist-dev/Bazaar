namespace Bazaar.Server.Mirror.Postgres;

/// <summary>
/// The provider this project declares for the Mirror module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral Mirror port and is composed by the host with <c>AddBazaarMirrorPostgres</c>.
/// </summary>
public static class MirrorPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "mirror-postgres";
}
