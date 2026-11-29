namespace Bazaar.Server.Hive.Postgres;

/// <summary>
/// The provider this project declares for the Hive module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral Hive port and is composed by the host with <c>AddBazaarHivePostgres</c>.
/// </summary>
public static class HivePostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "hive-postgres";
}
