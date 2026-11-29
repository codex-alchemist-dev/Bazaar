namespace Bazaar.Server.Engines.Postgres;

/// <summary>
/// The provider this project declares for the Engines module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral Engines port and is composed by the host with <c>AddBazaarEnginesPostgres</c>.
/// </summary>
public static class EnginesPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "engines-postgres";
}
