namespace Bazaar.Server.Agents.Recovery;

/// <summary>Seam over <see cref="IAgentLeaseRecovery"/> so the hook can be tested with a fixed report.</summary>
public interface ILeaseRecoveryRunner
{
    Task<LeaseRecoveryReport> RecoverAsync(CancellationToken ct);
}

/// <summary>Something that must flush state on graceful stop. Implementations should honour the token; the hook bounds them by the shutdown timeout.</summary>
public interface IShutdownCheckpointParticipant
{
    Task CheckpointAsync(CancellationToken ct);
}
