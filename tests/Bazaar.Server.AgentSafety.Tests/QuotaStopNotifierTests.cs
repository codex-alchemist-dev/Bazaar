using Bazaar.Contracts.Gc;
using Bazaar.Server.Agents.Scheduling;
using Bazaar.Server.AgentSafety.Budgets;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Security.Budgets;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.AgentSafety.Tests;

/// <summary>The quota stop is shown as one readable notice in the agent's last GC (doc 06, owner 2026-12-12).</summary>
public sealed class QuotaStopNotifierTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 12, 8, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class RecordingWriter : IGcLogWriter
    {
        public List<AppendRequest> Requests { get; } = [];

        public Task<AppendResult> AppendAsync(AppendRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult<AppendResult>(null!);
        }

        public Task<IReadOnlyList<AppendResult>> AppendManyAsync(IReadOnlyList<AppendRequest> requests, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class FixedGc(Guid? gc) : IAgentLastGcSource
    {
        public Task<Guid?> LastGcAsync(Guid agentId, CancellationToken cancellationToken) => Task.FromResult(gc);
    }

    private static readonly TokenBudgetDecision _hourFull = new(false, TokenBudgetWindow.Hour, 0, TimeSpan.FromMinutes(20));

    [Fact]
    public async Task A_stop_posts_one_readable_system_notice_in_the_last_gc_and_repeats_do_not_post_again()
    {
        var writer = new RecordingWriter();
        var gc = Guid.CreateVersion7();
        var agent = Guid.CreateVersion7();
        var notifier = new QuotaStopNotifier(writer, new FixedGc(gc), time: new FakeTimeProvider(_now));

        await notifier.NotifyAsync(agent, _hourFull, Ct);
        await notifier.NotifyAsync(agent, _hourFull, Ct);

        var request = Assert.Single(writer.Requests);
        Assert.Equal(gc, request.GcId);
        Assert.Equal(GcEventKinds.System, request.Kind);
        Assert.Contains("agent_quota_reached", request.PayloadJson, StringComparison.Ordinal);
        Assert.Contains("hour token quota is used up", request.PayloadJson, StringComparison.Ordinal);
        Assert.Contains("about 20 min", request.PayloadJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_decision_that_allows_or_names_no_window_posts_nothing()
    {
        var writer = new RecordingWriter();
        var notifier = new QuotaStopNotifier(writer, new FixedGc(Guid.CreateVersion7()));

        await notifier.NotifyAsync(Guid.CreateVersion7(), new TokenBudgetDecision(true, null, 5, TimeSpan.Zero), Ct);
        await notifier.NotifyAsync(Guid.CreateVersion7(), new TokenBudgetDecision(false, null, 0, TimeSpan.MaxValue), Ct);

        Assert.Empty(writer.Requests);
    }

    [Fact]
    public async Task An_agent_never_woken_by_a_gc_line_has_nowhere_to_show_it_and_a_failing_writer_changes_nothing()
    {
        var none = new RecordingWriter();
        await new QuotaStopNotifier(none, new FixedGc(null)).NotifyAsync(Guid.CreateVersion7(), _hourFull, Ct);
        Assert.Empty(none.Requests);

        var failing = new QuotaStopNotifier(new ThrowingWriter(), new FixedGc(Guid.CreateVersion7()));
        await failing.NotifyAsync(Guid.CreateVersion7(), _hourFull, Ct);
    }

    [Fact]
    public async Task The_turn_check_and_the_wake_gate_both_show_the_stop()
    {
        var store = new InMemoryTokenBudgetStore();
        var service = new TokenBudgetService(
            new TokenBudgetOptions { HourlyTokens = 10, DailyTokens = 1_000_000, WeeklyTokens = 10_000_000 }, store, new FakeTimeProvider(_now));
        var writer = new RecordingWriter();
        var notifier = new QuotaStopNotifier(writer, new FixedGc(Guid.CreateVersion7()), time: new FakeTimeProvider(_now));
        var agent = Guid.CreateVersion7();
        await service.Record(agent.ToString("D"), 10, Ct);

        Assert.False((await new TurnTokenBudgetAdapter(service, notice: notifier).CheckAsync(agent, Ct)).Allowed);
        Assert.False((await new TokenBudgetWakeGate(service, notifier).CheckAsync(agent, Ct)).Allowed);

        Assert.Single(writer.Requests);
    }

    private sealed class ThrowingWriter : IGcLogWriter
    {
        public Task<AppendResult> AppendAsync(AppendRequest request, CancellationToken ct) => throw new InvalidOperationException("down");

        public Task<IReadOnlyList<AppendResult>> AppendManyAsync(IReadOnlyList<AppendRequest> requests, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
