using Bazaar.Contracts.Gateway;
using Bazaar.Server.Gateway.Usage;
using Bazaar.Server.Observatory;
using Bazaar.Server.WorkLife.Scheduler.Abstractions;

namespace Bazaar.Server.WorkLife.Reports.Tests;

internal sealed class FakeHours(params UsageHourRow[] rows) : IUsageHourReader
{
    public ValueTask<IReadOnlyList<UsageHourRow>> ReadAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<UsageHourRow>>([.. rows.Where(r => r.Hour >= from && r.Hour < until)]);
}

/// <summary>Model "priced" costs 0.001 USD per input token; every other model has no price.</summary>
internal sealed class FakePrices : IUsageCostCalculator
{
    public decimal? Price(GatewayUsageRecord record) => record.ModelId == "priced" ? record.Tokens.Input * 0.001m : null;
}

internal sealed class FakeSchedules(params AgentShiftEntry[] entries) : IAgentScheduleSource
{
    public ValueTask<IReadOnlyList<AgentShiftEntry>> ListAsync(CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<AgentShiftEntry>>(entries);
}

internal sealed class FakeAccepted(Dictionary<string, int> perAgent) : IAcceptedItemSource
{
    public ValueTask<int> CountAcceptedAsync(IReadOnlyList<string> agentIds, DateTimeOffset from, DateTimeOffset until, CancellationToken ct) =>
        ValueTask.FromResult(agentIds.Sum(a => perAgent.GetValueOrDefault(a)));
}

internal sealed class FakeGuardrails(Dictionary<string, GuardrailReading> perFirstAgent) : IGuardrailSource
{
    public ValueTask<GuardrailReading> ReadAsync(IReadOnlyList<string> agentIds, DateTimeOffset from, DateTimeOffset until, CancellationToken ct) =>
        ValueTask.FromResult(perFirstAgent[agentIds[0]]);
}

internal static class Fixtures
{
    public static readonly Guid AgentA = Guid.Parse("00000000-0000-0000-0000-00000000000a");
    public static readonly Guid AgentB = Guid.Parse("00000000-0000-0000-0000-00000000000b");

    public static AgentShiftEntry Entry(Guid id, string tz, string shiftsJson, string? curfewJson = null) =>
        new(id, new AgentSchedule(tz, ScheduleJsonCodec.ParseShifts(shiftsJson), ScheduleJsonCodec.ParseCurfew(curfewJson)), []);

    /// <summary>A row of <paramref name="inputTokens"/> input tokens: priced at 0.001 USD each unless the model is not "priced".</summary>
    public static UsageHourRow Row(Guid agent, DateTimeOffset hour, long inputTokens, int calls = 10, string model = "priced", long cacheRead = 0, int errors = 0, int estimated = 0) =>
        new(hour, agent.ToString("D"), "anthropic", model, GatewayIdentity.Native, calls, new GatewayTokenUsage(inputTokens, 0, 0, cacheRead, 0, 0), errors, estimated);

    public static DateTimeOffset Utc(int y, int mo, int d, int h = 0, int mi = 0) => new(y, mo, d, h, mi, 0, TimeSpan.Zero);

    public static ShiftCostReportService Service(
        UsageHourRow[] rows,
        AgentShiftEntry[] schedules,
        IAcceptedItemSource? accepted = null,
        IGuardrailSource? guardrails = null,
        IUsageCostCalculator? prices = null,
        ShiftCostReportOptions? options = null) =>
        new(new FakeHours(rows), prices ?? new FakePrices(), new FakeSchedules(schedules), accepted, guardrails, null, options ?? new ShiftCostReportOptions());
}
