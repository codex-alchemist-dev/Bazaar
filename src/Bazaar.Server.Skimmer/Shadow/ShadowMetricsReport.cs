using Bazaar.Server.Skimmer.Data;
using Bazaar.Server.Skimmer.Digest;
using Bazaar.Server.Skimmer.Settings;
using Cdax.Settings;

namespace Bazaar.Server.Skimmer.Shadow;

/// <summary>
/// The promotion-gate report (doc 13, "Measurement"): reads every labelled shadow decision and computes <see cref="ShadowMetrics"/> with the
/// limits <c>skimmer.promotion_min_labels</c> and <c>skimmer.promotion_max_miss_bound_bp</c>. Read only: it changes no mode, threshold or label,
/// and <see cref="ShadowMetrics.ReadyForPromotion"/> is advice, since the owner approves any change of mode.
/// </summary>
public sealed class ShadowMetricsReport(IShadowLabelSource source, ISettingStore settings)
{
    /// <summary>Computes the metrics over the labels stored now.</summary>
    public async Task<ShadowMetrics> ComputeAsync(CancellationToken ct)
    {
        var labelled = await source.ListLabelledShadowAsync(ct).ConfigureAwait(false);
        var minLabels = await settings.GetAsync(SkimmerSettings.PromotionMinLabelsKey, cancellationToken: ct).ConfigureAwait(false);
        var maxBound = await settings.GetAsync(SkimmerSettings.PromotionMaxMissBoundBpKey, cancellationToken: ct).ConfigureAwait(false);
        return ShadowMetrics.Compute(
            labelled.Select(l => new LabelledDecision(
                new GateDecision(l.Decision.AgentId, l.Decision.GcId, l.Decision.Seq, l.Decision.Path, l.Decision.Decision, l.Decision.Category, l.Decision.ScoreBp, l.Decision.Shadow),
                l.ShouldWake)),
            minLabels,
            maxBound);
    }
}
