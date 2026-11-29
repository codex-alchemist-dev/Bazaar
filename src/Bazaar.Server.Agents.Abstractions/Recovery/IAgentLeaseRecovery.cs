namespace Bazaar.Server.Agents.Recovery;

/// <summary>Counts from one recovery pass. Every count is zero on a pass that finds nothing to do.</summary>
public sealed record LeaseRecoveryReport(int ExpiredLeases, int TurnsAbandoned, int StepsAbandoned, int StepsUnknown, int ItemsReleased);

/// <summary>
/// Crash recovery for expired agent leases (doc 06, "Concurrency and recovery"). For each expired lease, in one atomic unit: the
/// lease is removed, the agent's running turns are abandoned, unfinished steps are marked (a model call or an idempotent tool call
/// is abandoned so it can be re-issued; any other tool, post or memory step is unknown so the model is told), and the dead
/// holder's claimed inbox items return to pending. Completed steps are never touched. A live or renewed lease is never touched.
/// Running a pass again finds nothing new.
/// </summary>
public interface IAgentLeaseRecovery
{
    /// <summary>Runs one recovery pass over every expired lease.</summary>
    Task<LeaseRecoveryReport> RecoverExpiredAsync(CancellationToken ct = default);
}
