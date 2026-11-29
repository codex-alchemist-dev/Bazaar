namespace Bazaar.Admin.Postgres;

/// <summary>
/// The provider this project declares for the bazaar-admin program (module manifest rule, section F). It supplies the Postgres apply
/// gate that opens the database for setup apply and the TUI, and the composition roots of those programs use it directly.
/// </summary>
public static class AdminPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "admin-postgres";
}
