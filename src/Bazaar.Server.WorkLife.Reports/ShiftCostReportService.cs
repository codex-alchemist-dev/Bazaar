using Bazaar.Contracts.Gateway;
using Bazaar.Server.Gateway.Usage;
using Bazaar.Server.Observatory;
using Bazaar.Server.WorkLife.Scheduler.Abstractions;
using Cdax.Settings;

namespace Bazaar.Server.WorkLife.Reports;

/// <summary>Builds the shift cost report (doc 09, WP11) from the schedules, the <c>usage_hour</c> rollup and the optional outcome ports. Read only.</summary>
public sealed class ShiftCostReportService(
    IUsageHourReader usage,
    IUsageCostCalculator? prices,
    IAgentScheduleSource? schedules,
    IAcceptedItemSource? accepted,
    IGuardrailSource? guardrails,
    ISettingStore? settings,
    ShiftCostReportOptions options)
{
    private const string _noAcceptedSource =
        "no accepted-item source is registered (the outcome ledger records pull requests, not Kanban items)";

    /// <summary>Builds the report. The window is widened to whole hours because the rollup is hourly.</summary>
    public async ValueTask<ShiftCostReport> BuildAsync(ShiftCostRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var from = UsageRollup.FloorToHour(request.FromUtc);
        var until = UsageRollup.FloorToHour(request.UntilUtc);
        if (until < request.UntilUtc)
        {
            until = until.AddHours(1);
        }

        var notes = new List<string>();
        var rows = await usage.ReadAsync(from, until, ct).ConfigureAwait(false);

        var entries = schedules is null ? [] : await schedules.ListAsync(ct).ConfigureAwait(false);
        if (schedules is null)
        {
            notes.Add("no schedule source is registered, so every agent is reported as unscheduled");
        }

        var scheduleById = entries.ToDictionary(e => e.AgentId.ToString("D"), e => e.Schedule, StringComparer.OrdinalIgnoreCase);
        if (prices is null)
        {
            notes.Add("no cost calculator is registered, so every row is unpriced");
        }

        var basis = prices is null ? null : new CostBasisCollector(prices);

        decimal? Price(UsageHourRow r) => prices?.Price(Synthetic(r));

        var inScope = request.AgentIds is { } ids
            ? ids.Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : scheduleById.Keys.Concat(rows.Select(r => r.AgentId)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        if (basis is not null)
        {
            var scope = inScope.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var r in rows.Where(r => scope.Contains(r.AgentId)))
            {
                if (Price(r) is not null)
                {
                    basis.Priced(Synthetic(r));
                }
            }
        }

        var body = await BodyAsync(inScope, scheduleById, rows, Price, from, until, ct).ConfigureAwait(false);
        if (accepted is null)
        {
            notes.Add("cost per accepted item is unavailable: " + _noAcceptedSource);
        }

        if (body.Total.UnpricedCalls > 0m)
        {
            notes.Add($"{body.Total.UnpricedCalls:0.##} calls have no price in the price table; their cost is left out, not counted as zero");
        }

        if (body.Total.EstimatedCalls > 0m)
        {
            notes.Add($"{body.Total.EstimatedCalls:0.##} calls have estimated token counts");
        }

        var armReports = new List<ShiftArmReport>();
        ShiftComparison? comparison = null;
        if (request.Arms.Count == 2)
        {
            foreach (var arm in request.Arms)
            {
                var armBody = await BodyAsync(arm.AgentIds, scheduleById, rows, Price, from, until, ct).ConfigureAwait(false);
                var reading = guardrails is null
                    ? null
                    : await guardrails.ReadAsync(arm.AgentIds, from, until, ct).ConfigureAwait(false);
                armReports.Add(new ShiftArmReport(arm.Label, ShiftConfigs(arm.AgentIds, scheduleById), armBody, reading));
            }

            if (guardrails is null)
            {
                notes.Add("no guardrail source is registered: CI pass rate, revert rate and owner rejection rate are unavailable");
            }

            comparison = ShiftComparer.Compare(armReports[0], armReports[1], await CostBarAsync(ct).ConfigureAwait(false), options.GuardrailTolerancePct);
        }

        var isEmpty = rows.Count == 0 && body.Agents.All(a => !a.HasSchedule);
        if (rows.Count == 0)
        {
            notes.Add("the usage_hour rollup has no rows in the window");
        }

        var costBasis = basis?.Result() ?? new PriceBasisResult(PriceBasis.Estimate, "no price rows");
        return new ShiftCostReport(from, until, costBasis.Label, ShiftCostLabels.HourAttribution, isEmpty, notes, body, armReports, comparison, costBasis.Reason);
    }

    private async ValueTask<ShiftCostBody> BodyAsync(
        IReadOnlyList<string> agents,
        Dictionary<string, AgentSchedule> scheduleById,
        IReadOnlyList<UsageHourRow> rows,
        Func<UsageHourRow, decimal?> price,
        DateTimeOffset from,
        DateTimeOffset until,
        CancellationToken ct)
    {
        int? count = null;
        if (accepted is not null)
        {
            count = await accepted.CountAcceptedAsync(agents, from, until, ct).ConfigureAwait(false);
        }

        return ShiftCostAnalyzer.Analyze(agents, scheduleById, rows, price, from, until, count, _noAcceptedSource);
    }

    private static IReadOnlyList<string> ShiftConfigs(IReadOnlyList<string> agents, Dictionary<string, AgentSchedule> scheduleById) =>
        [.. agents
            .Where(scheduleById.ContainsKey)
            .Select(a => scheduleById[a])
            .Select(s => s.Tz + " " + ScheduleJsonCodec.ToJson(s.Shifts))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];

    private async ValueTask<int> CostBarAsync(CancellationToken ct)
    {
        var fallback = WorkLifeSettings.ShiftCostBarPct.Default;
        if (settings is null)
        {
            return fallback;
        }

        try
        {
            return await settings.GetAsync(WorkLifeSettings.ShiftCostBarPct, cancellationToken: ct).ConfigureAwait(false);
        }
        catch (InvalidSettingValueException)
        {
            return fallback;
        }
    }

    /// <summary>The calculator prices <see cref="GatewayUsageRecord"/>; cost is linear in tokens, so one row is priced as one synthetic record at its hour.</summary>
    private static GatewayUsageRecord Synthetic(UsageHourRow r) =>
        new(Guid.Empty, r.Hour, r.AgentId, null, r.ProviderId, string.Empty, r.ModelId, null, r.Identity, r.Tokens, 0,
            UsageStatus.Success, null, null, r.EstimatedCalls > 0, null);
}
