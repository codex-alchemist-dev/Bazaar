using Bazaar.Server.Twin.Prose;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Twin.Tests;

public sealed class TwinRebuildTests
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    private static TwinFactEntry Fact(string project, string subject) =>
        new(project, "dependency", subject, "1", 1, TwinFactState.Active, TwinTrust.AgentVerified, "repo-file",
            [new TwinSourceRef("repo-file", "p.props", "abc")], null, DateTimeOffset.UnixEpoch);

    private sealed class Producer(string name, Func<string, IReadOnlyList<TwinFactEntry>> produce) : ITwinFactProducer
    {
        public string Name => name;

        public Task<IReadOnlyList<TwinFactEntry>> ProduceAsync(string projectId, CancellationToken ct) => Task.FromResult(produce(projectId));
    }

    private sealed class CountingBuilder : ITwinBuilder
    {
        public List<string> Rebuilt { get; } = [];

        public bool Fail { get; set; }

        public Task<TwinRebuildResult> RebuildAsync(string projectId, CancellationToken ct)
        {
            if (Fail)
            {
                throw new InvalidOperationException("boom");
            }

            Rebuilt.Add(projectId);
            return Task.FromResult(new TwinRebuildResult(TwinRebuildOutcome.Replaced, 0, []));
        }
    }

    [Fact]
    public async Task With_no_producer_the_store_is_left_alone()
    {
        var store = new InMemoryTwinFactStore();
        await store.UpsertAsync([Fact("alpha", "A")], _ct);

        var result = await new TwinBuilder(store, []).RebuildAsync("alpha", _ct);

        Assert.Equal(TwinRebuildOutcome.NoProducers, result.Outcome);
        Assert.Equal(TwinFactState.Active, (await store.ListAsync("alpha", _ct)).Single().State);
    }

    [Fact]
    public async Task When_every_producer_answers_the_project_is_replaced()
    {
        var store = new InMemoryTwinFactStore();
        await store.UpsertAsync([Fact("alpha", "Old")], _ct);
        var producers = new ITwinFactProducer[]
        {
            new Producer("deps", p => [Fact(p, "A")]),
            new Producer("prs", p => [Fact(p, "B"), Fact("other", "ignored")]),
        };

        var result = await new TwinBuilder(store, producers).RebuildAsync("alpha", _ct);

        Assert.Equal(TwinRebuildOutcome.Replaced, result.Outcome);
        Assert.Equal(2, result.FactCount);
        var facts = await store.ListAsync("alpha", _ct);
        Assert.Equal(TwinFactState.Superseded, facts.Single(f => f.Subject == "Old").State);
        Assert.Empty(await store.ListAsync("other", _ct));
    }

    [Fact]
    public async Task A_failing_producer_supersedes_nothing_and_is_reported()
    {
        var store = new InMemoryTwinFactStore();
        await store.UpsertAsync([Fact("alpha", "FromBrokenSource")], _ct);
        var producers = new ITwinFactProducer[]
        {
            new Producer("ok", p => [Fact(p, "A")]),
            new Producer("broken", _ => throw new InvalidOperationException("source down")),
        };

        var result = await new TwinBuilder(store, producers).RebuildAsync("alpha", _ct);

        Assert.Equal(TwinRebuildOutcome.Partial, result.Outcome);
        Assert.Equal(["broken"], result.FailedProducers);
        var facts = await store.ListAsync("alpha", _ct);
        Assert.Equal(TwinFactState.Active, facts.Single(f => f.Subject == "FromBrokenSource").State);
        Assert.Contains(facts, f => f.Subject == "A");
    }

    [Fact]
    public async Task A_merge_marks_stale_at_once_and_rebuilds_on_the_next_run()
    {
        var store = new InMemoryTwinFactStore();
        await store.UpsertAsync([Fact("alpha", "A")], _ct);
        var builder = new CountingBuilder();
        var coordinator = new TwinRebuildCoordinator(store, builder, new TwinRebuildOptions(), new FakeTimeProvider());

        await coordinator.NotifyAsync("alpha", TwinChangeKind.PullRequestMerged, _ct);

        Assert.Equal(TwinFactState.Stale, (await store.ListAsync("alpha", _ct)).Single().State);
        Assert.Equal(["alpha"], await coordinator.RunDueAsync(_ct));
        Assert.Empty(coordinator.PendingProjects);
    }

    [Fact]
    public async Task Kanban_edits_wait_for_the_debounce_and_each_edit_restarts_it()
    {
        var clock = new FakeTimeProvider();
        var builder = new CountingBuilder();
        var coordinator = new TwinRebuildCoordinator(new InMemoryTwinFactStore(), builder, new TwinRebuildOptions(), clock);
        await coordinator.RunDueAsync(_ct);

        await coordinator.NotifyAsync("alpha", TwinChangeKind.KanbanEdited, _ct);
        clock.Advance(TimeSpan.FromMinutes(9));
        Assert.Empty(await coordinator.RunDueAsync(_ct));
        await coordinator.NotifyAsync("alpha", TwinChangeKind.KanbanEdited, _ct);
        clock.Advance(TimeSpan.FromMinutes(9));
        Assert.Empty(await coordinator.RunDueAsync(_ct));
        clock.Advance(TimeSpan.FromMinutes(2));

        Assert.Equal(["alpha"], await coordinator.RunDueAsync(_ct));
    }

    [Fact]
    public async Task An_urgent_change_is_not_delayed_by_a_kanban_edit()
    {
        var clock = new FakeTimeProvider();
        var coordinator = new TwinRebuildCoordinator(new InMemoryTwinFactStore(), new CountingBuilder(), new TwinRebuildOptions(), clock);
        await coordinator.NotifyAsync("alpha", TwinChangeKind.CiCompleted, _ct);
        await coordinator.NotifyAsync("alpha", TwinChangeKind.KanbanEdited, _ct);

        Assert.Equal(["alpha"], await coordinator.RunDueAsync(_ct));
    }

    [Fact]
    public async Task The_weekly_full_rebuild_covers_every_known_project_and_a_failure_is_retried()
    {
        var clock = new FakeTimeProvider();
        var store = new InMemoryTwinFactStore();
        await store.UpsertAsync([Fact("alpha", "A"), Fact("beta", "B")], _ct);
        var builder = new CountingBuilder();
        var coordinator = new TwinRebuildCoordinator(store, builder, new TwinRebuildOptions(), clock);
        await coordinator.RunDueAsync(_ct);

        clock.Advance(TimeSpan.FromDays(7));
        builder.Fail = true;
        Assert.Empty(await coordinator.RunDueAsync(_ct));
        Assert.Equal(["alpha", "beta"], coordinator.PendingProjects);

        builder.Fail = false;
        Assert.Equal(["alpha", "beta"], await coordinator.RunDueAsync(_ct));
    }

    [Fact]
    public void Rebuild_options_come_from_configuration_and_bad_values_fall_back()
    {
        var good = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:Twin:KanbanDebounceMinutes"] = "2",
            ["Bazaar:Twin:FullRebuildDays"] = "1",
        }).Build();
        var bad = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:Twin:KanbanDebounceMinutes"] = "-5",
            ["Bazaar:Twin:FullRebuildDays"] = "x",
        }).Build();

        Assert.Equal(new TwinRebuildOptions(TimeSpan.FromMinutes(2), TimeSpan.FromDays(1)), TwinComponent.ReadRebuildOptions(good));
        Assert.Equal(new TwinRebuildOptions(), TwinComponent.ReadRebuildOptions(bad));
    }
}
