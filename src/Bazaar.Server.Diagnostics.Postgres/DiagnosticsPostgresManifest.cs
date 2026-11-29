namespace Bazaar.Server.Diagnostics.Postgres;

/// <summary>
/// The provider this project declares for the Diagnostics module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral Diagnostics port and is composed by the host with <c>AddBazaarDiagnosticsPostgres</c>.
/// </summary>
public static class DiagnosticsPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "diagnostics-postgres";
}
