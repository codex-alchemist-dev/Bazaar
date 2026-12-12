using Bazaar.Server.Skimmer.Rules;

namespace Bazaar.Server.Skimmer.Shadow;

/// <summary>A shadow decision with its label: whether the agent should have been woken for the message.</summary>
/// <param name="Decision">The recorded shadow decision.</param>
/// <param name="ShouldWake">The label from owner review or outcomes (doc 13, "Measurement").</param>
public sealed record LabelledDecision(Bazaar.Server.Skimmer.Digest.GateDecision Decision, bool ShouldWake);

/// <summary>
/// The shadow metrics view (doc 13, "Measurement"). Rates are basis points, or null when the denominator is zero.
/// </summary>
/// <param name="Labelled">Labelled decisions counted.</param>
/// <param name="WouldPromote">Scored-path wakes that shadow mode would have promoted.</param>
/// <param name="TruePromotions">Would-promote decisions whose label says the agent should wake.</param>
/// <param name="FalsePromotions">Would-promote decisions whose label says it should not (false wakes).</param>
/// <param name="Misses">Deferred decisions whose label says the agent should have woken.</param>
/// <param name="PrecisionBasisPoints">TruePromotions over WouldPromote.</param>
/// <param name="MissRateBasisPoints">Misses over every labelled message that should wake.</param>
/// <param name="MissUpperBoundBasisPoints">The 95% upper bound of the miss rate: 3/n for zero misses (doc 13, "Measurement"), the exact one-sided binomial bound otherwise.</param>
/// <param name="ReadyForPromotion">True when enough should-wake labels exist, no mention, DM or critical message was missed, and the miss upper bound is within the limit. Advice for the owner, and the live path's fail-closed gate.</param>
/// <param name="ShouldWakeLabels">Labelled messages that should wake: the denominator of the miss bound, and what <c>skimmer.promotion_min_labels</c> counts.</param>
/// <param name="RulePathMisses">Deferred should-wake decisions on the mention, DM or critical path. Doc 13 requires zero.</param>
public sealed record ShadowMetrics(
    int Labelled,
    int WouldPromote,
    int TruePromotions,
    int FalsePromotions,
    int Misses,
    int? PrecisionBasisPoints,
    int? MissRateBasisPoints,
    int? MissUpperBoundBasisPoints,
    bool ReadyForPromotion,
    int ShouldWakeLabels = 0,
    int RulePathMisses = 0)
{
    /// <summary>Computes the metrics. Only shadow records count; non-shadow records are ignored.</summary>
    /// <param name="labelled">The labelled decisions.</param>
    /// <param name="minLabels"><c>skimmer.promotion_min_labels</c>.</param>
    /// <param name="maxMissBoundBasisPoints"><c>skimmer.promotion_max_miss_bound_bp</c>.</param>
    public static ShadowMetrics Compute(IEnumerable<LabelledDecision> labelled, int minLabels = 150, int maxMissBoundBasisPoints = 200)
    {
        ArgumentNullException.ThrowIfNull(labelled);
        int total = 0, promote = 0, truePromote = 0, miss = 0, positives = 0, ruleMiss = 0;
        foreach (var l in labelled.Where(l => l.Decision.Shadow))
        {
            total++;
            var wakes = l.Decision.Decision == GateDecisions.Wake;
            if (l.ShouldWake)
            {
                positives++;
                if (!wakes)
                {
                    miss++;
                    if (l.Decision.Path is GatePaths.Mention or GatePaths.Dm or GatePaths.Critical)
                    {
                        ruleMiss++;
                    }
                }
            }

            if (wakes && l.Decision.Path == GatePaths.Scored)
            {
                promote++;
                if (l.ShouldWake)
                {
                    truePromote++;
                }
            }
        }

        int? upper = positives == 0 ? null : (int)Math.Ceiling(UpperBound(miss, positives) * 10000);
        return new ShadowMetrics(
            total,
            promote,
            truePromote,
            promote - truePromote,
            miss,
            promote == 0 ? null : (int)Math.Round(truePromote * 10000.0 / promote),
            positives == 0 ? null : (int)Math.Round(miss * 10000.0 / positives),
            upper,
            positives >= minLabels && ruleMiss == 0 && upper is { } u && u <= maxMissBoundBasisPoints,
            positives,
            ruleMiss);
    }

    /// <summary>The 95% one-sided upper bound of a miss rate: 3/n for zero misses (150 labels give 2%, 300 give 1%), otherwise the exact binomial bound.</summary>
    internal static double UpperBound(int misses, int n)
    {
        if (misses <= 0)
        {
            return Math.Min(1.0, 3.0 / n);
        }

        if (misses >= n)
        {
            return 1.0;
        }

        // Clopper-Pearson: the largest p with P(X <= misses | p) >= 0.05, found by bisection (the tail is decreasing in p).
        double lo = (double)misses / n, hi = 1.0;
        for (var i = 0; i < 60; i++)
        {
            var mid = (lo + hi) / 2;
            if (BinomialCdf(misses, n, mid) >= 0.05)
            {
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }

        return hi;
    }

    private static double BinomialCdf(int k, int n, double p)
    {
        double term = Math.Pow(1 - p, n), sum = term;
        for (var i = 1; i <= k; i++)
        {
            term *= (double)(n - i + 1) / i * (p / (1 - p));
            sum += term;
        }

        return sum;
    }
}
