namespace Bazaar.Server.ThinkingGc.Postgres;

/// <summary>
/// The provider this project declares for the ThinkingGc module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral ThinkingGc port and is composed by the host with <c>AddBazaarThinkingGcPostgres</c>.
/// </summary>
public static class ThinkingGcPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "thinking-gc-postgres";
}
