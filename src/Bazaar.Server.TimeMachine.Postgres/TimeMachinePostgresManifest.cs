namespace Bazaar.Server.TimeMachine.Postgres;

/// <summary>
/// The provider this project declares for the TimeMachine module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral TimeMachine port and is composed by the host with <c>AddBazaarTimeMachinePostgres</c>.
/// </summary>
public static class TimeMachinePostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "time-machine-postgres";
}
