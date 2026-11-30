using System.Text.Json;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Setup.FirstRun;

namespace Bazaar.Server.Alerts.Tests;

public sealed class AlertGcLinesTests
{
    private static readonly AlertTierRegistry _tiers = AlertTierRegistry.Default;
    private static readonly Guid _general = Guid.Parse("11111111-1111-7111-8111-111111111111");
    private static readonly DateTimeOffset _t0 = new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);

    private sealed class FakeWriter : IGcLogWriter
    {
        public List<AppendRequest> Sent { get; } = [];

        public Task<AppendResult> AppendAsync(AppendRequest request, CancellationToken ct)
        {
            if (Sent.Any(s => s.ClientMsgId == request.ClientMsgId))
            {
                return Task.FromResult(new AppendResult(request.GcId, Sent.Count, Guid.NewGuid(), true, _t0));
            }

            Sent.Add(request);
            return Task.FromResult(new AppendResult(request.GcId, Sent.Count, Guid.NewGuid(), false, _t0));
        }

        public Task<IReadOnlyList<AppendResult>> AppendManyAsync(IReadOnlyList<AppendRequest> requests, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class General(Guid? id) : IGeneralGcReader
    {
        public Task<Guid?> GetGeneralGcIdAsync(CancellationToken cancellationToken = default) => Task.FromResult(id);
    }

    private sealed class Head : IGcLogReader
    {
        public long Value { get; set; }

        public IAsyncEnumerable<GcEvent> ReadAsync(Guid gcId, long afterSeq, int limit, GcPrincipal viewer, CancellationToken ct) => throw new NotSupportedException();

        public Task<long> GetHeadSeqAsync(Guid gcId, CancellationToken ct) => Task.FromResult(Value);
    }

    private static AlertRecord A(string tier, string? gc = null, string? owner = null, string fp = "f") =>
        new(Guid.NewGuid(), "council", "council.escalation", fp, tier, AlertState.Open, "vote:1",
            gc is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["gc"] = gc },
            AlertSourceTrust.Clean, "owner", owner, _t0, null, null, null, null, null, _t0.AddHours(4), 1, _t0);

    private static AlertEvent Ev(AlertRecord a, string kind) => new(a.AlertId, kind, AlertActorKind.System, "p", _t0, null);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Opened_yellow_posts_a_system_event_with_ids_only_to_the_general_gc()
    {
        var w = new FakeWriter();
        var lines = new AlertGcLines(w, _tiers, new General(_general));
        var a = A("yellow");
        await lines.OnAlertChangedAsync(a, Ev(a, "opened"), Ct);
        var sent = Assert.Single(w.Sent);
        Assert.Equal(_general, sent.GcId);
        Assert.Equal(GcEventKinds.System, sent.Kind);
        Assert.Equal(AuthorKind.System, sent.AuthorKind);
        using var doc = JsonDocument.Parse(sent.PayloadJson!);
        Assert.Equal("alert.opened", doc.RootElement.GetProperty("kind").GetString());
        Assert.Equal(a.AlertId, doc.RootElement.GetProperty("alerts")[0].GetProperty("id").GetGuid());
        Assert.Null(sent.Message);
    }

    [Fact]
    public async Task The_producers_own_gc_wins_over_the_general_gc()
    {
        var own = Guid.NewGuid();
        var w = new FakeWriter();
        var a = A("red", own.ToString());
        await new AlertGcLines(w, _tiers, new General(_general)).OnAlertChangedAsync(a, Ev(a, "opened"), Ct);
        Assert.Equal(own, Assert.Single(w.Sent).GcId);
    }

    [Fact]
    public async Task Green_never_posts_and_no_gc_means_no_line()
    {
        var w = new FakeWriter();
        var a = A("green");
        await new AlertGcLines(w, _tiers, new General(_general)).OnAlertChangedAsync(a, Ev(a, "opened"), Ct);
        var y = A("yellow");
        await new AlertGcLines(w, _tiers, new General(null)).OnAlertChangedAsync(y, Ev(y, "opened"), Ct);
        await new AlertGcLines(w, _tiers).OnAlertChangedAsync(y, Ev(y, "opened"), Ct);
        Assert.Empty(w.Sent);
    }

    [Fact]
    public async Task Refreshes_snoozes_and_expiries_post_nothing()
    {
        var w = new FakeWriter();
        var a = A("red");
        foreach (var k in new[] { "refreshed", "snoozed", "snooze_ended", "expired", "reminder" })
        {
            await new AlertGcLines(w, _tiers, new General(_general)).OnAlertChangedAsync(a, Ev(a, k), Ct);
        }

        Assert.Empty(w.Sent);
    }

    [Fact]
    public async Task Acknowledge_and_resolve_post_their_own_lines()
    {
        var w = new FakeWriter();
        var lines = new AlertGcLines(w, _tiers, new General(_general));
        var a = A("red");
        await lines.OnAlertChangedAsync(a, Ev(a, "acknowledged"), Ct);
        await lines.OnAlertChangedAsync(a, Ev(a, "resolved"), Ct);
        Assert.Equal(2, w.Sent.Count);
    }

    [Fact]
    public async Task Only_the_owning_agent_is_mentioned_and_green_owners_are_not()
    {
        var agent = Guid.NewGuid();
        var w = new FakeWriter();
        var lines = new AlertGcLines(w, _tiers, new General(_general));
        var y = A("yellow", owner: agent.ToString());
        await lines.OnAlertChangedAsync(y, Ev(y, "opened"), Ct);
        Assert.Equal([agent], w.Sent[0].Mentions);
        var noOwner = A("yellow", owner: "not-a-guid", fp: "g");
        await lines.OnAlertChangedAsync(noOwner, Ev(noOwner, "opened"), Ct);
        Assert.Empty(w.Sent[1].Mentions);
    }

    [Fact]
    public async Task A_busy_gc_skips_a_yellow_reminder_but_never_a_red_one()
    {
        var w = new FakeWriter();
        var head = new Head { Value = 5 };
        var lines = new AlertGcLines(w, _tiers, new General(_general), head, new AlertGcOptions(MinLinesBetween: 20));
        var seed = A("yellow", fp: "seed");
        await lines.OnAlertChangedAsync(seed, Ev(seed, "opened"), Ct); // records the last line seq
        head.Value = 10; // only 9 messages since
        var y = A("yellow", fp: "y");
        await lines.DeliverAsync(new AlertReminderLine("", [y.AlertId], new Dictionary<string, int> { ["yellow"] = 1 }, false), [y], Ct);
        Assert.Single(w.Sent);
        var r = A("red", fp: "r");
        await lines.DeliverAsync(new AlertReminderLine("", [r.AlertId], new Dictionary<string, int> { ["red"] = 1 }, false), [r], Ct);
        Assert.Equal(2, w.Sent.Count);
        head.Value = 100;
        var y2 = A("yellow", fp: "y2");
        await lines.DeliverAsync(new AlertReminderLine("", [y2.AlertId], new Dictionary<string, int> { ["yellow"] = 1 }, false), [y2], Ct);
        Assert.Equal(3, w.Sent.Count);
    }

    [Fact]
    public async Task A_summary_line_lists_every_alert_in_one_event()
    {
        var w = new FakeWriter();
        var lines = new AlertGcLines(w, _tiers, new General(_general));
        var list = new[] { A("red", fp: "a"), A("yellow", fp: "b"), A("yellow", fp: "c") };
        await lines.DeliverAsync(new AlertReminderLine("", list.Select(x => x.AlertId).ToList(), new Dictionary<string, int> { ["red"] = 1, ["yellow"] = 2 }, true), list, Ct);
        var sent = Assert.Single(w.Sent);
        using var doc = JsonDocument.Parse(sent.PayloadJson!);
        Assert.Equal("alert.summary", doc.RootElement.GetProperty("kind").GetString());
        Assert.Equal(3, doc.RootElement.GetProperty("alerts").GetArrayLength());
    }

    [Fact]
    public async Task The_sweep_folds_several_due_alerts_for_one_gc_into_one_line()
    {
        var store = new FakeAlertStore();
        var clock = new TestClock(_t0);
        var life = new AlertLifecycle(_tiers, k => AlertDefaultPolicies.For(k, _tiers), TimeSpan.FromHours(24));
        var svc = new AlertService(life, store, [], clock);
        var gc = Guid.NewGuid().ToString();
        for (var i = 0; i < 5; i++)
        {
            await svc.PublishAsync(new AlertPublication("p", "k", $"f{i}", "yellow", "s", new Dictionary<string, string> { ["gc"] = gc }), Ct);
        }

        var w = new FakeWriter();
        var sweep = new AlertReminderSweep(life, store, svc, null, clock, null, [new AlertGcLines(w, _tiers, new General(_general))], _tiers);
        clock.Now = clock.Now.AddHours(4);
        Assert.Equal(5, await sweep.RunAsync(Ct));
        var sent = Assert.Single(w.Sent);
        Assert.Equal(Guid.Parse(gc), sent.GcId);
        using var doc = JsonDocument.Parse(sent.PayloadJson!);
        Assert.Equal("alert.summary", doc.RootElement.GetProperty("kind").GetString());
        Assert.Equal(5, doc.RootElement.GetProperty("alerts").GetArrayLength());
    }

    [Fact]
    public async Task A_failing_sink_does_not_stop_the_other_sinks()
    {
        var store = new FakeAlertStore();
        var clock = new TestClock(_t0);
        var life = new AlertLifecycle(_tiers, k => AlertDefaultPolicies.For(k, _tiers), TimeSpan.FromHours(24));
        var svc = new AlertService(life, store, [], clock);
        await svc.PublishAsync(new AlertPublication("p", "k", "f", "red", "s", new Dictionary<string, string>()), Ct);
        var good = new CountingSink();
        var sweep = new AlertReminderSweep(life, store, svc, null, clock, null, [new ThrowingSink(), good], _tiers);
        clock.Now = clock.Now.AddMinutes(15);
        await sweep.RunAsync(Ct);
        Assert.Equal(1, good.Count);
    }

    private sealed class ThrowingSink : IAlertReminderSink
    {
        public ValueTask DeliverAsync(AlertReminderLine line, IReadOnlyList<AlertRecord> alerts, CancellationToken ct = default) => throw new InvalidOperationException("boom");
    }

    private sealed class CountingSink : IAlertReminderSink
    {
        public int Count { get; private set; }

        public ValueTask DeliverAsync(AlertReminderLine line, IReadOnlyList<AlertRecord> alerts, CancellationToken ct = default)
        {
            Count++;
            return ValueTask.CompletedTask;
        }
    }
}
