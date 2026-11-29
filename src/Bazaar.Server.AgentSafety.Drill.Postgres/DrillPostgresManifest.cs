namespace Bazaar.Server.AgentSafety.Drill.Postgres;

/// <summary>
/// The provider this project declares for the Drill module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral Drill port and is composed by the host with <c>AddBazaarDrillPostgres</c>.
/// </summary>
public static class DrillPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "drill-postgres";
}
