namespace Bazaar.Server.Remote.Postgres;

/// <summary>
/// The provider this project declares for the Remote module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral Remote port and is composed by the host with <c>AddBazaarRemotePostgres</c>.
/// </summary>
public static class RemotePostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "remote-postgres";
}
