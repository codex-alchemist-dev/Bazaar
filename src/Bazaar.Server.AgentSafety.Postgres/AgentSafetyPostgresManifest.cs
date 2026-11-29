namespace Bazaar.Server.AgentSafety.Postgres;

/// <summary>
/// The provider this project declares for the AgentSafety module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral AgentSafety port and is composed by the host with <c>AddBazaarAgentSafetyPostgres</c>.
/// </summary>
public static class AgentSafetyPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "agent-safety-postgres";
}
