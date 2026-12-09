namespace Bazaar.Server.WorkLife.Reports;

/// <summary>
/// The doc 09 decision rule: shifts count as a cost control only if cost per accepted item falls by at least
/// <c>schedule.shift_cost_bar_pct</c> with the guardrails flat. "Flat" is not defined by the doc, so a guardrail is flat when the shift
/// arm is not worse than the control by more than a relative tolerance (operator setting, default 5 percent); better counts as flat.
/// </summary>
internal static class ShiftComparer
{
    public const string Passes = "passes";
    public const string Fails = "fails";
    public const string Inconclusive = "inconclusive";

    public static ShiftComparison Compare(
        ShiftArmReport control,
        ShiftArmReport treatment,
        int costBarPct,
        int guardrailTolerancePct)
    {
        var guardrails = new List<GuardrailResult>
        {
            Guard("cache_hit_ratio", control.Body.Total.CacheHitRatio, treatment.Body.Total.CacheHitRatio, higherIsBetter: true, guardrailTolerancePct),
            Guard("error_rate", Rate(control.Body.Total), Rate(treatment.Body.Total), higherIsBetter: false, guardrailTolerancePct),
            Guard("ci_pass_rate", Dec(control.Guardrails?.CiPassRate), Dec(treatment.Guardrails?.CiPassRate), higherIsBetter: true, guardrailTolerancePct),
            Guard("revert_rate", Dec(control.Guardrails?.RevertRate), Dec(treatment.Guardrails?.RevertRate), higherIsBetter: false, guardrailTolerancePct),
            Guard("owner_rejection_rate", Dec(control.Guardrails?.OwnerRejectionRate), Dec(treatment.Guardrails?.OwnerRejectionRate), higherIsBetter: false, guardrailTolerancePct),
        };

        decimal? shiftChange = control.Body.CostPerShift.Value is { } cs and > 0m && treatment.Body.CostPerShift.Value is { } ts
            ? (ts - cs) / cs * 100m
            : null;

        var c = control.Body.CostPerAcceptedItem;
        var t = treatment.Body.CostPerAcceptedItem;
        if (c.Value is null || t.Value is null)
        {
            var why = c.Value is null ? $"control: {c.Reason}" : $"shift arm: {t.Reason}";
            return new ShiftComparison(Inconclusive, "cost per accepted item is unavailable (" + why + ")", costBarPct, null, shiftChange, guardrailTolerancePct, guardrails);
        }

        if (c.Value <= 0m)
        {
            return new ShiftComparison(Inconclusive, "the control's cost per accepted item is zero, so no percent change exists", costBarPct, null, shiftChange, guardrailTolerancePct, guardrails);
        }

        var drop = (c.Value.Value - t.Value.Value) / c.Value.Value * 100m;
        if (c.Partial || t.Partial)
        {
            return new ShiftComparison(Inconclusive, "an arm has unpriced calls, so its cost is a lower bound and the arms are not comparable", costBarPct, drop, shiftChange, guardrailTolerancePct, guardrails);
        }

        var worse = guardrails.Where(g => g.Status == "worse").Select(g => g.Name).ToArray();
        if (drop < costBarPct)
        {
            return new ShiftComparison(Fails, $"cost per accepted item fell {drop:0.##} percent, below the {costBarPct} percent bar", costBarPct, drop, shiftChange, guardrailTolerancePct, guardrails);
        }

        if (worse.Length > 0)
        {
            return new ShiftComparison(Fails, $"cost per accepted item fell {drop:0.##} percent, but guardrails are worse: {string.Join(", ", worse)}", costBarPct, drop, shiftChange, guardrailTolerancePct, guardrails);
        }

        var notMeasured = guardrails.Where(g => g.Status == "unavailable").Select(g => g.Name).ToArray();
        var suffix = notMeasured.Length > 0 ? $" (guardrails not measured: {string.Join(", ", notMeasured)})" : string.Empty;
        return new ShiftComparison(Passes, $"cost per accepted item fell {drop:0.##} percent, at or above the {costBarPct} percent bar, with measured guardrails flat{suffix}", costBarPct, drop, shiftChange, guardrailTolerancePct, guardrails);
    }

    private static decimal? Dec(double? value) => value is { } v && double.IsFinite(v) ? (decimal)v : null;

    private static decimal? Rate(UsageBucket bucket) => bucket.Calls > 0m ? bucket.ErrorCalls / bucket.Calls : null;

    private static GuardrailResult Guard(string name, decimal? control, decimal? treatment, bool higherIsBetter, int tolerancePct)
    {
        if (control is null || treatment is null)
        {
            return new GuardrailResult(name, control, treatment, "unavailable");
        }

        var tolerance = tolerancePct / 100m;
        var worse = higherIsBetter
            ? treatment < control * (1m - tolerance)
            : treatment > control * (1m + tolerance);
        return new GuardrailResult(name, control, treatment, worse ? "worse" : "flat");
    }
}
