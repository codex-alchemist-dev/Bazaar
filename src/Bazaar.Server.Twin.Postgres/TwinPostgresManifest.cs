namespace Bazaar.Server.Twin.Postgres;

/// <summary>
/// The provider this project declares for its neutral module (module manifest rule, section F). It supplies the Postgres fact store
/// behind the Twin's neutral port and is composed by the host through its <c>Add…Postgres</c> registration.
/// </summary>
public static class TwinPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "twin-postgres";
}
