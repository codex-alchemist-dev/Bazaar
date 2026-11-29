namespace Bazaar.Server.Retention.Gateway.Postgres;

/// <summary>
/// The provider this project declares for the gateway retention feature (module manifest rule, section F). It supplies the Postgres
/// store for <c>gw_usage</c> and is composed by the host through <c>AddBazaarGatewayRetentionPostgres</c>.
/// </summary>
public static class RetentionGatewayPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "retention-gateway-postgres";
}
