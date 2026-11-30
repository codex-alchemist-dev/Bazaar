namespace Bazaar.Server.Skimmer.Data;

/// <summary>A shadow decision with the answer to "should the agent have been woken", from its strongest label.</summary>
/// <param name="Decision">The stored decision.</param>
/// <param name="ShouldWake">True when the label says the agent should have woken, false when it should have deferred.</param>
public sealed record LabelledWakeDecision(WakeDecisionRecord Decision, bool ShouldWake);

/// <summary>
/// Reads shadow decisions that carry a label (doc 13, "Measurement"). The shadow metrics are computed over these rows. When a decision
/// has several labels, the strongest wins: owner review, then outcome, then agent flag; within one source the newest. Unlabelled
/// decisions are not returned. The Postgres provider implements it.
/// </summary>
public interface IShadowLabelSource
{
    /// <summary>Every labelled shadow decision, oldest first.</summary>
    Task<IReadOnlyList<LabelledWakeDecision>> ListLabelledShadowAsync(CancellationToken ct);
}
