using Bazaar.Server.Skimmer.Data;

namespace Bazaar.Server.Skimmer.Labels;

/// <summary>
/// Writes the <c>outcome</c> labels (doc 13, "Measurement"): once a shadow decision's window has closed, the agent either replied to or
/// acted on the message (the agent should have been woken: <c>should_wake</c>) or did not (<c>should_defer</c>). One label per decision;
/// the source never offers a decision that already has one. It changes no mode, threshold or decision.
/// Both stores are optional: without either, the service writes nothing, so a host without the label store still runs the gate.
/// </summary>
public sealed class OutcomeLabelService(IGateLabelStore? labels, IShadowOutcomeSource? outcomes)
{
    /// <summary>The attention window of doc 13: sixty minutes.</summary>
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromMinutes(60);

    /// <summary>Labels up to <paramref name="limit"/> decisions of one GC whose window has closed. Returns how many labels were written.</summary>
    public async Task<int> RunOnceAsync(Guid gcId, DateTimeOffset now, int limit, CancellationToken ct, TimeSpan? window = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        if (labels is null || outcomes is null)
        {
            return 0;
        }

        var due = await outcomes.ListDueAsync(gcId, window ?? DefaultWindow, now, limit, ct).ConfigureAwait(false);
        foreach (var candidate in due)
        {
            // The agent's own behaviour is the evidence, so the agent is the labeller.
            await labels.InsertAsync(
                new NewGateLabel(
                    Guid.CreateVersion7(),
                    candidate.DecisionId,
                    candidate.Attended ? GateLabelValues.ShouldWake : GateLabelValues.ShouldDefer,
                    GateLabelValues.SourceOutcome,
                    candidate.AgentId),
                ct).ConfigureAwait(false);
        }

        return due.Count;
    }
}
