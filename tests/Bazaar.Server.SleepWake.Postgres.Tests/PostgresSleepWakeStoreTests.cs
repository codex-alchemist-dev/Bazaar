using Cdax.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.SleepWake.Postgres.Tests;

/// <summary>The durable schedule and transition stores against PostgreSQL over the shipped <c>sleep_wake</c> migration.</summary>
public class PostgresSleepWakeStoreTests
{
    private static readonly DateTimeOffset _t0 = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
    private static readonly Principal _owner = Principal.User("owner");
    private static readonly Principal _system = Principal.Service("sleep-wake");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SleepScheduleEntry Entry(string service = "local-inference", SleepScheduleKind kind = SleepScheduleKind.DailyAt, string spec = "03:30 Europe/Berlin", int hours = 1, bool enabled = true) =>
        new(0, service, kind, spec, _t0.AddHours(hours), enabled, _owner);

    private static SleepTransition Transition(int minute, string service = "local-inference", SleepState from = SleepState.Running, SleepState to = SleepState.Draining, string trigger = "idle", int? ms = 120) =>
        new(_t0.AddMinutes(minute), service, "4.7.2", from, to, trigger, _system, ms);

    [Fact]
    public async Task An_added_schedule_gets_an_id_and_reads_back_unchanged()
    {
        await using var db = await SleepWakeDatabase.OpenAsync(Ct);
        var store = new PostgresSleepScheduleStore(db.DataSource);

        var added = await store.AddAsync(Entry(), Ct);
        var listed = Assert.Single(await store.ListAsync(Ct));

        Assert.True(added.Id > 0);
        Assert.Equal(added, listed);
        Assert.Equal(_owner, listed.CreatedBy);
        Assert.Equal(SleepScheduleKind.DailyAt, listed.Kind);
        Assert.Equal("03:30 Europe/Berlin", listed.Spec);
    }

    [Fact]
    public async Task Every_schedule_kind_round_trips_and_ids_rise_in_list_order()
    {
        await using var db = await SleepWakeDatabase.OpenAsync(Ct);
        var store = new PostgresSleepScheduleStore(db.DataSource);

        var a = await store.AddAsync(Entry(kind: SleepScheduleKind.Interval, spec: "PT6H"), Ct);
        var b = await store.AddAsync(Entry(kind: SleepScheduleKind.Once, spec: "2026-12-01T03:00:00Z"), Ct);
        var c = await store.AddAsync(Entry(), Ct);

        var listed = await store.ListAsync(Ct);

        Assert.Equal([a.Id, b.Id, c.Id], listed.Select(e => e.Id));
        Assert.True(a.Id < b.Id && b.Id < c.Id);
        Assert.Equal([SleepScheduleKind.Interval, SleepScheduleKind.Once, SleepScheduleKind.DailyAt], listed.Select(e => e.Kind));
    }

    [Fact]
    public async Task An_update_moves_the_next_wake_and_the_enabled_flag_and_keeps_the_creator()
    {
        await using var db = await SleepWakeDatabase.OpenAsync(Ct);
        var store = new PostgresSleepScheduleStore(db.DataSource);
        var added = await store.AddAsync(Entry(), Ct);

        await store.UpdateAsync(added with { NextWakeAt = _t0.AddDays(1), Enabled = false, CreatedBy = Principal.User("someone-else") }, Ct);

        var back = Assert.Single(await store.ListAsync(Ct));
        Assert.Equal(_t0.AddDays(1), back.NextWakeAt);
        Assert.False(back.Enabled);
        Assert.Equal(_owner, back.CreatedBy);
    }

    [Fact]
    public async Task Updating_or_removing_an_unknown_id_does_nothing_and_a_remove_deletes_the_row()
    {
        await using var db = await SleepWakeDatabase.OpenAsync(Ct);
        var store = new PostgresSleepScheduleStore(db.DataSource);
        var keep = await store.AddAsync(Entry(), Ct);
        var drop = await store.AddAsync(Entry("other"), Ct);

        await store.UpdateAsync(Entry() with { Id = 9999 }, Ct);
        await store.RemoveAsync(9999, Ct);
        await store.RemoveAsync(drop.Id, Ct);

        Assert.Equal([keep], await store.ListAsync(Ct));
    }

    [Fact]
    public async Task Schedules_survive_a_new_store_instance_and_ids_are_not_reused_after_a_remove()
    {
        await using var db = await SleepWakeDatabase.OpenAsync(Ct);
        var first = await new PostgresSleepScheduleStore(db.DataSource).AddAsync(Entry(), Ct);
        await new PostgresSleepScheduleStore(db.DataSource).RemoveAsync(first.Id, Ct);

        var again = await new PostgresSleepScheduleStore(db.DataSource).AddAsync(Entry(), Ct);

        Assert.True(again.Id > first.Id);
        Assert.Single(await new PostgresSleepScheduleStore(db.DataSource).ListAsync(Ct));
    }

    [Fact]
    public async Task A_schedule_with_a_blank_service_or_spec_is_refused_before_the_database()
    {
        await using var db = await SleepWakeDatabase.OpenAsync(Ct);
        var store = new PostgresSleepScheduleStore(db.DataSource);

        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await store.AddAsync(Entry(" "), Ct));
        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await store.AddAsync(Entry(spec: ""), Ct));
        Assert.Empty(await store.ListAsync(Ct));
    }

    [Fact]
    public async Task Transitions_come_back_newest_first_for_one_service_with_state_trigger_actor_and_duration()
    {
        await using var db = await SleepWakeDatabase.OpenAsync(Ct);
        var store = new PostgresSleepTransitionStore(db.DataSource);

        await store.AppendAsync(Transition(1), Ct);
        await store.AppendAsync(Transition(2, from: SleepState.Draining, to: SleepState.Sleeping, trigger: "idle", ms: null), Ct);
        await store.AppendAsync(Transition(3, from: SleepState.Sleeping, to: SleepState.Waking, trigger: "request"), Ct);
        await store.AppendAsync(Transition(4, service: "other"), Ct);

        var recent = await store.RecentAsync("local-inference", 10, Ct);

        Assert.Equal([SleepState.Waking, SleepState.Sleeping, SleepState.Draining], recent.Select(t => t.To));
        Assert.Equal(Transition(3, from: SleepState.Sleeping, to: SleepState.Waking, trigger: "request"), recent[0]);
        Assert.Null(recent[1].DurationMs);
        Assert.Equal(_system, recent[1].Actor);
        Assert.Equal("4.7.2", recent[1].Version);
    }

    [Fact]
    public async Task Every_sleep_state_round_trips()
    {
        await using var db = await SleepWakeDatabase.OpenAsync(Ct);
        var store = new PostgresSleepTransitionStore(db.DataSource);
        var states = Enum.GetValues<SleepState>();
        for (var i = 0; i < states.Length; i++)
        {
            await store.AppendAsync(Transition(i, from: states[i], to: states[(i + 1) % states.Length]), Ct);
        }

        var recent = await store.RecentAsync("local-inference", 100, Ct);

        Assert.Equal(states.Length, recent.Count);
        Assert.Equal(states, recent.OrderBy(t => t.At).Select(t => t.From));
    }

    [Fact]
    public async Task The_count_limits_the_result_and_zero_or_less_returns_nothing()
    {
        await using var db = await SleepWakeDatabase.OpenAsync(Ct);
        var store = new PostgresSleepTransitionStore(db.DataSource);
        for (var i = 0; i < 5; i++)
        {
            await store.AppendAsync(Transition(i), Ct);
        }

        Assert.Equal(2, (await store.RecentAsync("local-inference", 2, Ct)).Count);
        Assert.Empty(await store.RecentAsync("local-inference", 0, Ct));
        Assert.Empty(await store.RecentAsync("local-inference", -1, Ct));
        Assert.Empty(await store.RecentAsync("nobody", 5, Ct));
    }

    [Fact]
    public async Task A_transition_without_a_service_or_trigger_is_refused_and_a_down_database_throws()
    {
        await using var db = await SleepWakeDatabase.OpenAsync(Ct);
        var store = new PostgresSleepTransitionStore(db.DataSource);

        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await store.AppendAsync(Transition(0, service: " "), Ct));
        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await store.AppendAsync(Transition(0, trigger: ""), Ct));

        await using var dead = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1;Pooling=false");
        await Assert.ThrowsAnyAsync<Exception>(async () => await new PostgresSleepTransitionStore(dead).AppendAsync(Transition(0), Ct));
    }

    [Fact]
    public void The_manifest_is_an_optional_provider_that_depends_on_sleep_wake()
    {
        var m = SleepWakePostgresComponent.ManifestDefinition;

        Assert.Equal("sleep-wake-postgres", m.Id);
        Assert.Equal(ComponentKind.Provider, m.Kind);
        Assert.True(m.EnabledByDefault);
        Assert.Empty(m.DependsOn);
        Assert.Equal(["sleep-wake"], m.SoftDependsOn);
        Assert.False(string.IsNullOrWhiteSpace(m.Description));
        Assert.NotEmpty(m.Tags!);
    }

    [Fact]
    public void The_postgres_stores_replace_the_session_stores_in_either_registration_order()
    {
        using var data = NpgsqlDataSource.Create("Host=localhost");
        var before = new ServiceCollection().AddSingleton(data);
        before.AddSingleton<ISleepScheduleStore, SessionSleepScheduleStore>();
        before.AddSingleton<ISleepTransitionStore, SessionSleepTransitionStore>();
        before.AddBazaarSleepWakePostgres();

        var after = new ServiceCollection().AddSingleton(data);
        after.AddBazaarSleepWakePostgres();
        after.TryAddSingleton<ISleepScheduleStore, SessionSleepScheduleStore>();
        after.TryAddSingleton<ISleepTransitionStore, SessionSleepTransitionStore>();

        foreach (var services in new[] { before, after })
        {
            using var provider = services.BuildServiceProvider();
            Assert.IsType<PostgresSleepScheduleStore>(provider.GetRequiredService<ISleepScheduleStore>());
            Assert.IsType<PostgresSleepTransitionStore>(provider.GetRequiredService<ISleepTransitionStore>());
        }
    }
}
