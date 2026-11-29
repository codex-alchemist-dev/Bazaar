namespace Bazaar.Server.Skimmer.Data;

/// <summary>Reads the wake decisions that an agent flag points at (doc 13, "Feedback"). The Postgres provider implements it.</summary>
public interface IWakeDecisionReader
{
    /// <summary>The most recent decision for one (gc, seq, agent), across prompt versions, or null.</summary>
    Task<WakeDecisionRecord?> FindLatestAsync(Guid gcId, long seq, Guid agentId, CancellationToken ct);
}
