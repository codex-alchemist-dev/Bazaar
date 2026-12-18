using Bazaar.Server.AgentSafety.Budgets;
using Bazaar.Server.PsychWard.Abstractions;
using Bazaar.Server.Security.Budgets;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.AgentSafety.Tests;

/// <summary>The per-agent token quota as the turn runner and the wake loop see it (doc 48 section 11), over the real service and an in-memory store.</summary>
public sealed class TokenBudgetGatesTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 10, 8, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (TokenBudgetService Service, ITokenBudgetStore Store) Build(long hour, IWardTriggerIntake? ward = null, ITokenBudgetStore? store = null)
    {
        store ??= new InMemoryTokenBudgetStore();
        var service = new TokenBudgetService(
            new TokenBudgetOptions { HourlyTokens = hour, DailyTokens = 1_000_000, WeeklyTokens = 10_000_000 }, store, new FakeTimeProvider(_now), ward);
        return (service, store);
    }

    [Fact]
    public async Task The_turn_budget_allows_until_a_booked_spend_fills_the_window_and_then_denies_naming_it()
    {
        var (service, _) = Build(hour: 100);
        var budget = new TurnTokenBudgetAdapter(service);
        var agent = Guid.CreateVersion7();

        Assert.True((await budget.CheckAsync(agent, Ct)).Allowed);
        await budget.RecordAsync(agent, 100, Ct);

        var denied = await budget.CheckAsync(agent, Ct);
        Assert.False(denied.Allowed);
        Assert.Contains("hour", denied.Reason, StringComparison.Ordinal);
        Assert.True((await budget.CheckAsync(Guid.CreateVersion7(), Ct)).Allowed, "another agent has its own quota");
    }

    [Fact]
    public async Task An_allowed_check_reports_the_tokens_left_for_the_meter()
    {
        // Doc 06 "Harness profiles" item 1: the per-step meter shows the quota left.
        var (service, _) = Build(hour: 100);
        var budget = new TurnTokenBudgetAdapter(service);
        var agent = Guid.CreateVersion7();
        await budget.RecordAsync(agent, 40, Ct);

        var allowed = await budget.CheckAsync(agent, Ct);

        Assert.True(allowed.Allowed);
        // Peek asks for room for one more token, so the tightest window reports 59 or 60 depending on that probe.
        Assert.InRange(allowed.Remaining.GetValueOrDefault(-1), 59, 60);
    }

    [Fact]
    public async Task A_booked_spend_may_overshoot_the_window_and_the_next_check_denies()
    {
        var (service, _) = Build(hour: 100);
        var budget = new TurnTokenBudgetAdapter(service);
        var agent = Guid.CreateVersion7();
        await budget.RecordAsync(agent, 99, Ct);
        Assert.True((await budget.CheckAsync(agent, Ct)).Allowed);

        await budget.RecordAsync(agent, 5_000, Ct);

        Assert.False((await budget.CheckAsync(agent, Ct)).Allowed);
    }

    [Fact]
    public async Task A_breach_found_by_a_check_tells_the_psych_ward_once_per_check_and_a_failing_ward_changes_nothing()
    {
        var ward = new CountingWard();
        var (service, _) = Build(hour: 10, ward);
        var budget = new TurnTokenBudgetAdapter(service, ward);
        var agent = Guid.CreateVersion7();
        await budget.RecordAsync(agent, 10, Ct);

        var denied = await budget.CheckAsync(agent, Ct);

        Assert.False(denied.Allowed);
        Assert.Equal(1, ward.TokenHardStops);

        ward.Throw = true;
        Assert.False((await budget.CheckAsync(agent, Ct)).Allowed);
    }

    [Fact]
    public async Task A_spend_that_cannot_be_read_denies_with_no_window_and_tells_the_ward_nothing()
    {
        var ward = new CountingWard();
        var (service, _) = Build(hour: 100, ward, new UnavailableTokenBudgetStore(new Bazaar.Degradation.DegradedPart("agent-safety", "token-budget", ["NpgsqlDataSource"])));
        var budget = new TurnTokenBudgetAdapter(service, ward);

        var denied = await budget.CheckAsync(Guid.CreateVersion7(), Ct);

        Assert.False(denied.Allowed);
        Assert.Contains("cannot be read", denied.Reason, StringComparison.Ordinal);
        Assert.Equal(0, ward.TokenHardStops);
    }

    [Fact]
    public async Task The_wake_gate_denies_an_agent_whose_quota_is_used_up_and_never_reports_or_records()
    {
        var ward = new CountingWard();
        var (service, store) = Build(hour: 50, ward);
        var gate = new TokenBudgetWakeGate(service);
        var agent = Guid.CreateVersion7();

        Assert.True((await gate.CheckAsync(agent, Ct)).Allowed);
        await service.Record(agent.ToString("D"), 50, Ct);
        var denied = await gate.CheckAsync(agent, Ct);
        var before = (await store.LoadSince(agent.ToString("D"), _now.AddDays(-9), Ct)).Count;
        await gate.CheckAsync(agent, Ct);

        Assert.False(denied.Allowed);
        Assert.Contains("hour", denied.Reason, StringComparison.Ordinal);
        Assert.Equal(0, ward.TokenHardStops);
        Assert.Equal(before, (await store.LoadSince(agent.ToString("D"), _now.AddDays(-9), Ct)).Count);
    }

    [Fact]
    public async Task The_wake_gate_denies_when_the_spend_cannot_be_read()
    {
        var (service, _) = Build(hour: 50, store: new UnavailableTokenBudgetStore(new Bazaar.Degradation.DegradedPart("agent-safety", "token-budget", ["NpgsqlDataSource"])));

        var decision = await new TokenBudgetWakeGate(service).CheckAsync(Guid.CreateVersion7(), Ct);

        Assert.False(decision.Allowed);
    }

    private sealed class CountingWard : IWardTriggerIntake
    {
        public int TokenHardStops;
        public bool Throw;

        public Task<WardOutcome> ReportTokenHardStopAsync(Guid agentId, string limitName, CancellationToken cancellationToken)
        {
            TokenHardStops++;
            return Throw ? throw new InvalidOperationException("ward down") : Task.FromResult(new WardOutcome(true, null, null));
        }

        public Task<WardOutcome?> ReportOutcomesAsync(Guid agentId, string tag, IReadOnlyList<bool> recentFailedNewestFirst, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<WardOutcome> ReportCanaryUseAsync(Guid agentId, string detail, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<WardOutcome?> ReportDeniedCallsAsync(Guid agentId, int deniedCount, string detail, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<WardOutcome> SelfReferAsync(Guid agentId, string reason, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<WardOutcome> OwnerReferAsync(Guid agentId, string reason, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
