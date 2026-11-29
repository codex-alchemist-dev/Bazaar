namespace Bazaar.Server.Setup.Probes.Postgres;

/// <summary>
/// The provider this project declares for the setup probes (module manifest rule, section F). It supplies the PostgreSQL reader behind the
/// probes' neutral <c>IPostgresServerReader</c> port and is composed by the setup host.
/// </summary>
public static class SetupProbesPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "setup-probes-postgres";
}
