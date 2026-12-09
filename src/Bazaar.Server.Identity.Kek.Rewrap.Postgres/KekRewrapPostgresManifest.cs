namespace Bazaar.Server.Identity.Kek.Rewrap;

/// <summary>
/// The provider this project declares for the KEK re-wrap command (module manifest rule, section F). It supplies the Postgres stores
/// and audit sink of <c>kek rewrap</c> behind the neutral KEK ports and is used by the host start-up command.
/// </summary>
public static class KekRewrapPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "identity-kek-rewrap-postgres";
}
