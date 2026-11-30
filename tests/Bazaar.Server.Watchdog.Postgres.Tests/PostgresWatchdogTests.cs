using Cdax.Core;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Watchdog.Postgres.Tests;

/// <summary>The durable event sink, event reader and boot store against PostgreSQL over the shipped <c>watchdog</c> migration.</summary>
public class PostgresWatchdogTests
{
    private static readonly DateTimeOffset _t0 = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
    private static readonly Principal _watchdog = Principal.Service("watchdog");
    private static readonly Principal _operator = Principal.User("owner");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WatchdogEvent Event(string kind, int minute = 0, string service = "turn-runner", string? instance = "i1", string? version = "1.0.0", double? silent = null, Principal? actor = null) =>
        new(kind, service, instance, version, silent, actor ?? _watchdog, _t0.AddMinutes(minute));

    [Fact]
    public async Task An_event_is_stored_with_its_actor_and_read_back_newest_first()
    {
        await using var db = await WatchdogDatabase.OpenAsync(Ct);
        var sink = new PostgresWatchdogEventSink(db.DataSource);

        await sink.PublishAsync(Event(WatchdogEventKinds.Silent, 1, silent: 95.4), Ct);
        await sink.PublishAsync(Event(WatchdogEventKinds.Recovered, 2), Ct);
        await sink.PublishAsync(Event(WatchdogEventKinds.Retired, 3, actor: _operator), Ct);
        await sink.PublishAsync(Event(WatchdogEventKinds.Silent, 4, service: "other"), Ct);

        var events = await new PostgresWatchdogEventReader(db.DataSource).RecentAsync("turn-runner", 10, Ct);

        Assert.Equal([WatchdogEventKinds.Retired, WatchdogEventKinds.Recovered, WatchdogEventKinds.Silent], events.Select(e => e.Kind));
        Assert.Equal(_operator, events[0].Actor);
        Assert.Equal(_watchdog, events[2].Actor);
        Assert.Equal(95, events[2].SilentForSeconds);
        Assert.Equal("i1", events[2].InstanceId);
        Assert.Equal("1.0.0", events[2].Version);
        Assert.Equal(_t0.AddMinutes(1), events[2].At);
    }

    [Fact]
    public async Task An_event_without_an_instance_or_a_silence_stores_nulls_and_writes_no_version()
    {
        await using var db = await WatchdogDatabase.OpenAsync(Ct);
        var sink = new PostgresWatchdogEventSink(db.DataSource);

        await sink.PublishAsync(Event(WatchdogEventKinds.Registered, instance: null, version: null), Ct);

        var reader = new PostgresWatchdogEventReader(db.DataSource);
        var only = Assert.Single(await reader.RecentAsync("turn-runner", 5, Ct));
        Assert.Null(only.InstanceId);
        Assert.Null(only.Version);
        Assert.Null(only.SilentForSeconds);
        Assert.Empty(await reader.VersionsSeenAsync("turn-runner", Ct));
    }

    [Fact]
    public async Task Versions_seen_keep_the_first_and_the_last_time_per_instance_and_version()
    {
        await using var db = await WatchdogDatabase.OpenAsync(Ct);
        var sink = new PostgresWatchdogEventSink(db.DataSource);

        await sink.PublishAsync(Event(WatchdogEventKinds.VersionChanged, 1, version: "1.0.0"), Ct);
        await sink.PublishAsync(Event(WatchdogEventKinds.Recovered, 9, version: "1.0.0"), Ct);
        await sink.PublishAsync(Event(WatchdogEventKinds.VersionChanged, 5, version: "1.1.0"), Ct);
        await sink.PublishAsync(Event(WatchdogEventKinds.Silent, 0, version: "1.0.0"), Ct);

        var versions = await new PostgresWatchdogEventReader(db.DataSource).VersionsSeenAsync("turn-runner", Ct);

        Assert.Equal(2, versions.Count);
        var first = versions.Single(v => v.Version == "1.0.0");
        Assert.Equal(_t0, first.FirstSeen);
        Assert.Equal(_t0.AddMinutes(9), first.LastSeen);
        Assert.Equal(_t0.AddMinutes(5), versions.Single(v => v.Version == "1.1.0").FirstSeen);
    }

    [Fact]
    public async Task The_count_is_clamped_and_history_survives_a_new_reader()
    {
        await using var db = await WatchdogDatabase.OpenAsync(Ct);
        var sink = new PostgresWatchdogEventSink(db.DataSource);
        for (var i = 0; i < 5; i++)
        {
            await sink.PublishAsync(Event(WatchdogEventKinds.Silent, i), Ct);
        }

        Assert.Single(await new PostgresWatchdogEventReader(db.DataSource).RecentAsync("turn-runner", 0, Ct));
        Assert.Equal(3, (await new PostgresWatchdogEventReader(db.DataSource).RecentAsync("turn-runner", 3, Ct)).Count);
        Assert.Equal(5, (await new PostgresWatchdogEventReader(db.DataSource).RecentAsync("turn-runner", 100000, Ct)).Count);
    }

    [Fact]
    public async Task A_blank_service_or_kind_is_refused_and_a_down_database_throws()
    {
        await using var db = await WatchdogDatabase.OpenAsync(Ct);
        var sink = new PostgresWatchdogEventSink(db.DataSource);

        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await sink.PublishAsync(Event(WatchdogEventKinds.Silent, service: " "), Ct));
        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await sink.PublishAsync(Event(""), Ct));

        await using var dead = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1;Pooling=false");
        await Assert.ThrowsAnyAsync<Exception>(async () => await new PostgresWatchdogEventSink(dead).PublishAsync(Event(WatchdogEventKinds.Silent), Ct));
    }

    [Fact]
    public async Task A_boot_is_begun_then_completed_once_and_an_unfinished_boot_stays_incomplete()
    {
        await using var db = await WatchdogDatabase.OpenAsync(Ct);
        var boots = new PostgresWatchdogBootStore(db.DataSource);

        var finished = await boots.BeginAsync(_t0, """{"phase":"start","steps":[]}""", Ct);
        var crashed = await boots.BeginAsync(_t0.AddMinutes(10), """{"phase":"start","steps":["db"]}""", Ct);
        Assert.True(await boots.CompleteAsync(finished, _t0.AddSeconds(8), """{"phase":"done","steps":["db","gc"]}""", Ct));
        Assert.False(await boots.CompleteAsync(finished, _t0.AddSeconds(9), """{"phase":"again"}""", Ct));
        Assert.False(await boots.CompleteAsync(9999, _t0.AddSeconds(9), "{}", Ct));

        var recent = await boots.RecentAsync(10, Ct);

        Assert.Equal([crashed, finished], recent.Select(b => b.BootId));
        Assert.False(recent[0].Complete);
        Assert.Null(recent[0].FinishedAt);
        Assert.True(recent[1].Complete);
        Assert.Equal(_t0.AddSeconds(8), recent[1].FinishedAt);
        Assert.Contains("\"done\"", recent[1].ReportJson, StringComparison.Ordinal);
        Assert.Equal(_t0, recent[1].StartedAt);
    }

    [Fact]
    public async Task A_report_that_is_not_json_is_refused_before_it_reaches_the_database()
    {
        await using var db = await WatchdogDatabase.OpenAsync(Ct);
        var boots = new PostgresWatchdogBootStore(db.DataSource);

        await Assert.ThrowsAsync<ArgumentException>(() => boots.BeginAsync(_t0, "not json", Ct));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => boots.BeginAsync(_t0, " ", Ct));
        Assert.Empty(await boots.RecentAsync(10, Ct));
    }

    [Fact]
    public void The_manifest_is_an_optional_provider_that_depends_on_the_watchdog()
    {
        var m = WatchdogPostgresComponent.ManifestDefinition;

        Assert.Equal("watchdog-postgres", m.Id);
        Assert.Equal(ComponentKind.Provider, m.Kind);
        Assert.True(m.EnabledByDefault);
        Assert.Empty(m.DependsOn);
        Assert.Equal(["watchdog"], m.SoftDependsOn);
        Assert.False(string.IsNullOrWhiteSpace(m.Description));
        Assert.NotEmpty(m.Tags!);
    }

    [Fact]
    public void The_sink_is_added_beside_the_existing_sinks_and_registering_twice_adds_it_once()
    {
        using var data = NpgsqlDataSource.Create("Host=localhost");
        var services = new ServiceCollection().AddSingleton(data);
        services.AddSingleton<IWatchdogEventSink, OtherSink>();
        services.AddBazaarWatchdogPostgres();
        services.AddBazaarWatchdogPostgres();

        using var provider = services.BuildServiceProvider();

        var sinks = provider.GetServices<IWatchdogEventSink>().Select(x => x.GetType()).ToArray();
        Assert.Equal([typeof(OtherSink), typeof(PostgresWatchdogEventSink)], sinks);
        Assert.NotNull(provider.GetRequiredService<PostgresWatchdogBootStore>());
        Assert.NotNull(provider.GetRequiredService<PostgresWatchdogEventReader>());
    }

    private sealed class OtherSink : IWatchdogEventSink
    {
        public ValueTask PublishAsync(WatchdogEvent evt, CancellationToken ct) => ValueTask.CompletedTask;
    }
}
