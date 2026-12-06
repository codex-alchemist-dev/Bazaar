using Bazaar.Server.Skimmer.Data;

namespace Bazaar.Server.Skimmer.Labels;

/// <summary>
/// Owner review of the offline set (doc 13, "Measurement"): the owner says, for a recorded decision, whether the agent should have been
/// woken. One <c>gate_labels</c> row with source <c>owner_review</c>. Unlike an agent flag, the owner may label a correct decision too,
/// which is what gives the miss rate a denominator. Labels never change the gate's thresholds or mode.
/// </summary>
public sealed class OwnerReviewService(IGateLabelStore labels, IWakeDecisionReader decisions)
{
    /// <summary>Labels the decision for (gc, seq, agent) as one the agent should have been woken for, or should not have been.</summary>
    public async Task<FlagResult> LabelAsync(Guid agentId, Guid gcId, long seq, bool shouldWake, Guid owner, CancellationToken ct)
    {
        if (agentId == Guid.Empty) throw new ArgumentException("The agent id must not be empty.", nameof(agentId));
        if (gcId == Guid.Empty) throw new ArgumentException("The GC id must not be empty.", nameof(gcId));
        if (seq < 1) throw new ArgumentOutOfRangeException(nameof(seq), seq, "The sequence number must be at least 1.");
        if (owner == Guid.Empty) throw new ArgumentException("The owner id must not be empty.", nameof(owner));

        var decision = await decisions.FindLatestAsync(gcId, seq, agentId, ct).ConfigureAwait(false);
        if (decision is null)
            return new FlagResult(false, "not found");

        await labels.InsertAsync(
            new NewGateLabel(Guid.CreateVersion7(), decision.Id, shouldWake ? GateLabelValues.ShouldWake : GateLabelValues.ShouldDefer, GateLabelValues.SourceOwnerReview, owner),
            ct).ConfigureAwait(false);
        return new FlagResult(true, "recorded");
    }
}
