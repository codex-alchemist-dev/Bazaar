namespace Bazaar.Server.Gateway.Postgres;

/// <summary>
/// The provider this project declares for the gateway feature (module manifest rule, section F). It supplies the Postgres stores
/// behind the gateway's in-memory defaults and is composed by the host through <c>AddBazaarGatewayPostgres</c>.
/// </summary>
public static class GatewayPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "gateway-postgres";
}
