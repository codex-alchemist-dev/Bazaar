namespace Bazaar.Server.ColumnSeal.Postgres;

/// <summary>
/// The provider this project declares for the ColumnSeal module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral ColumnSeal port and is composed by the host with <c>AddBazaarColumnSealPostgres</c>.
/// </summary>
public static class ColumnSealPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "column-seal-postgres";
}
