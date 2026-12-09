namespace Bazaar.Server.WorkLife.Reports;

/// <summary>The fixed labels every report carries.</summary>
public static class ShiftCostLabels
{
    /// <summary>
    /// Every cost in a report is an estimate: the gateway price table has no provenance (re-audit C-12, owner decision pending),
    /// so no figure is a billed amount.
    /// </summary>
    public const string CostBasis = "estimate: price table has no provenance";

    /// <summary>How usage hours that straddle a shift edge are attributed.</summary>
    public const string HourAttribution =
        "usage_hour is hourly: an hour that straddles a shift edge is split between in-shift and off-shift by the fraction of the hour "
        + "inside the shift, assuming calls were spread evenly across the hour";
}

/// <summary>A figure that may be unavailable. <see cref="Value"/> is null exactly when <see cref="Reason"/> says why. Never zero as a stand-in.</summary>
/// <param name="Value">The figure, or null.</param>
/// <param name="Reason">Why the figure is unavailable. Null when it is present.</param>
/// <param name="Partial">True when the figure leaves out unpriced calls, so it is a lower bound.</param>
public sealed record Measure(decimal? Value, string? Reason, bool Partial = false)
{
    /// <summary>A present figure.</summary>
    public static Measure Of(decimal value, bool partial = false) => new(value, null, partial);

    /// <summary>An unavailable figure with the reason.</summary>
    public static Measure Unavailable(string reason) => new(null, reason);
}

/// <summary>One agent set that is compared in an A/B run.</summary>
/// <param name="Label">Name shown in the report.</param>
/// <param name="AgentIds">The agents in the arm.</param>
public sealed record ShiftArmRequest(string Label, IReadOnlyList<string> AgentIds);

/// <summary>A resolved request: every default is already applied.</summary>
/// <param name="FromUtc">Window start; floored to the hour by the report.</param>
/// <param name="UntilUtc">Window end; ceiled to the hour by the report.</param>
/// <param name="AgentIds">Restrict the report to these agents; null means every agent with a schedule or usage.</param>
/// <param name="Arms">Zero or two arms. The first is the control (always-on), the second the shift arm.</param>
public sealed record ShiftCostRequest(
    DateTimeOffset FromUtc,
    DateTimeOffset UntilUtc,
    IReadOnlyList<string>? AgentIds,
    IReadOnlyList<ShiftArmRequest> Arms);

/// <summary>
/// Usage totals for one attribution bucket. Calls are decimal because an hour split across a shift edge splits its calls.
/// </summary>
/// <param name="Calls">Calls, possibly fractional.</param>
/// <param name="ErrorCalls">Calls that ended in an error.</param>
/// <param name="EstimatedCalls">Calls whose tokens were estimated, never summed silently with billed figures.</param>
/// <param name="UnpricedCalls">Calls for which the price table has no price.</param>
/// <param name="CostUsd">Estimated cost: the sum of the priced rows, null when every row is unpriced. Partial when <see cref="UnpricedCalls"/> is above zero.</param>
/// <param name="CacheHitRatio">Cache-read tokens over cache-read, cache-write and uncached input tokens; null with no input-side tokens.</param>
public sealed record UsageBucket(
    decimal Calls,
    decimal ErrorCalls,
    decimal EstimatedCalls,
    decimal UnpricedCalls,
    decimal? CostUsd,
    decimal? CacheHitRatio);

/// <summary>One agent's shifts and usage.</summary>
public sealed record AgentShiftCost(
    string AgentId,
    bool HasSchedule,
    int ShiftCount,
    decimal ShiftHours,
    UsageBucket InShift,
    UsageBucket OffShift,
    UsageBucket Unscheduled,
    Measure CostPerShift);

/// <summary>The totals and per-agent rows for an agent set.</summary>
public sealed record ShiftCostBody(
    int ShiftCount,
    decimal ShiftHours,
    int StraddlingHourRows,
    UsageBucket InShift,
    UsageBucket OffShift,
    UsageBucket Unscheduled,
    UsageBucket Total,
    Measure CostPerShift,
    Measure AcceptedItems,
    Measure CostPerAcceptedItem,
    IReadOnlyList<AgentShiftCost> Agents);

/// <summary>One arm of an A/B run.</summary>
/// <param name="Label">The arm's name.</param>
/// <param name="ShiftConfigs">The distinct schedules the arm's agents run, as zone plus the stored shifts JSON.</param>
/// <param name="Body">The arm's totals.</param>
/// <param name="Guardrails">The guardrail rates, or null when no source is registered.</param>
public sealed record ShiftArmReport(string Label, IReadOnlyList<string> ShiftConfigs, ShiftCostBody Body, GuardrailReading? Guardrails);

/// <summary>How one guardrail moved from control to the shift arm.</summary>
/// <param name="Name">Guardrail name.</param>
/// <param name="Control">Control figure, or null.</param>
/// <param name="Treatment">Shift-arm figure, or null.</param>
/// <param name="Status"><c>flat</c> (not worse beyond the tolerance), <c>worse</c>, or <c>unavailable</c>.</param>
public sealed record GuardrailResult(string Name, decimal? Control, decimal? Treatment, string Status);

/// <summary>The doc 09 decision rule applied to two arms.</summary>
/// <param name="Verdict"><c>passes</c>, <c>fails</c> or <c>inconclusive</c>.</param>
/// <param name="Reason">One line saying why.</param>
/// <param name="CostBarPct">The bar: <c>schedule.shift_cost_bar_pct</c>.</param>
/// <param name="CostPerAcceptedItemDropPct">How far the shift arm's cost per accepted item is below the control's, in percent; negative when higher. Null when not computable.</param>
/// <param name="CostPerShiftChangePct">Change of cost per shift from control to the shift arm, in percent. Informational.</param>
/// <param name="GuardrailTolerancePct">How much worse a guardrail may be and still count as flat.</param>
/// <param name="Guardrails">Each guardrail with its status.</param>
public sealed record ShiftComparison(
    string Verdict,
    string Reason,
    int CostBarPct,
    decimal? CostPerAcceptedItemDropPct,
    decimal? CostPerShiftChangePct,
    int GuardrailTolerancePct,
    IReadOnlyList<GuardrailResult> Guardrails);

/// <summary>The shift cost report.</summary>
/// <param name="FromUtc">Effective window start (hour floor).</param>
/// <param name="UntilUtc">Effective window end (hour ceiling).</param>
/// <param name="CostBasis">Always <see cref="ShiftCostLabels.CostBasis"/>.</param>
/// <param name="HourAttribution">Always <see cref="ShiftCostLabels.HourAttribution"/>.</param>
/// <param name="IsEmpty">True when the window has no usage rows and no scheduled agents.</param>
/// <param name="Notes">Plain statements about missing sources and partial data.</param>
/// <param name="Body">Totals over the requested agents.</param>
/// <param name="Arms">The two arms, when requested.</param>
/// <param name="Comparison">The decision rule result, when two arms were requested.</param>
public sealed record ShiftCostReport(
    DateTimeOffset FromUtc,
    DateTimeOffset UntilUtc,
    string CostBasis,
    string HourAttribution,
    bool IsEmpty,
    IReadOnlyList<string> Notes,
    ShiftCostBody Body,
    IReadOnlyList<ShiftArmReport> Arms,
    ShiftComparison? Comparison);
