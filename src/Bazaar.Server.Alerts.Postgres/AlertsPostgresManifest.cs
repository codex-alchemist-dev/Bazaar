namespace Bazaar.Server.Alerts.Postgres;

/// <summary>
/// The provider this project declares for the Alert module (module manifest rule, section F). It supplies the Postgres store behind
/// <c>IAlertStore</c> and is composed by the host with <c>AddBazaarAlertsPostgres</c>. Migrations live in the <c>alerts</c> namespace.
/// </summary>
public static class AlertsPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "alerts-postgres";
}
