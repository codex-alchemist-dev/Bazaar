using Bazaar.Server.Skimmer.Digest;

namespace Bazaar.Server.Skimmer.Shadow;

/// <summary>Where shadow decisions are recorded and where the consumer's cursor comes from. The Postgres provider implements it.</summary>
public interface IShadowDecisionStore
{
    /// <summary>The highest seq already decided for this (gc, agent) under the current prompt version, or 0.</summary>
    Task<long> LastDecidedSeqAsync(Guid gcId, Guid agentId, CancellationToken ct);

    /// <summary>Records one decision. A repeat of the same (gc, seq, agent, prompt version) is a no-op and returns false.</summary>
    Task<bool> RecordAsync(GateDecision decision, string? modelId, CancellationToken ct);
}
