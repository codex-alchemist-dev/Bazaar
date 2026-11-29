namespace Bazaar.Server.Security.Postgres;

/// <summary>
/// The provider this project declares for the Security module (module manifest rule, section F). It supplies the Postgres stores
/// behind the neutral Security ports and is composed by the host with the Security Postgres registrations.
/// </summary>
public static class SecurityPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "security-postgres";
}
