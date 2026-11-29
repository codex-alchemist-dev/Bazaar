namespace Bazaar.Server.LoopGuard.Postgres;

/// <summary>
/// The provider this project declares for the LoopGuard module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral LoopGuard port and is composed by the host with <c>AddBazaarLoopGuardPostgres</c>.
/// </summary>
public static class LoopGuardPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "loop-guard-postgres";
}
