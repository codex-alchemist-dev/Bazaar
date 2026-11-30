using Bazaar.Server.Data.Migrations;
using Bazaar.Server.StatusIncidents.Abstractions;
using Bazaar.Testing.Postgres;
using Cdax.Core;
using Cdax.Database;
using Npgsql;

namespace Bazaar.Server.StatusIncidents.Postgres.Tests;

/// <summary>
/// The stores against PostgreSQL, over the base module's own migration (namespace <c>status_incidents</c>). The server comes from
/// <c>BAZAAR_TEST_PG</c>, or a Testcontainers container when it is unset (<see cref="PgSource"/>); these tests need Docker or that variable.
/// </summary>
public sealed class PostgresStoreTests
{
    private static readonly Principal _staff = Principal.User("staff");
    private static readonly DateTimeOffset _t0 = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static async Task<PgTestDatabase> OpenAsync(CancellationToken ct)
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        return await PgTestDatabase.CreateAsync("statusinc", MigrateAsync, ct);
    }

    private static async Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct) =>
        await new MigrationRunner(dataSource).MigrateAsync(
            new ComponentSql(typeof(StatusIncidentsComponent).Assembly), MigrateCommand.CurrentProvider(), ct);

    private static async Task SeedComponentsAsync(PostgresStatusComponentStore store, CancellationToken ct, params string[] ids)
    {
        foreach (var id in ids)
        {
            await store.UpsertComponentAsync(new StatusComponent(id, id.ToUpperInvariant(), 1), [], ct);
        }
    }

    [Fact]
    public async Task Components_and_sources_round_trip_and_the_sources_are_replaced_on_upsert()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var store = new PostgresStatusComponentStore(db.DataSource);

        await store.UpsertComponentAsync(new StatusComponent("api", "API", 2), [new ComponentSource("api", ComponentSourceKinds.KodoCategory, "gw"), new ComponentSource("api", ComponentSourceKinds.Manual, "m")], ct);
        await store.UpsertComponentAsync(new StatusComponent("web", "Web", 1, Enabled: false), [], ct);
        await store.UpsertComponentAsync(new StatusComponent("api", "API v2", 2), [new ComponentSource("api", ComponentSourceKinds.Manual, "m")], ct);

        var components = await store.ListComponentsAsync(ct);
        Assert.Equal(["web", "api"], components.Select(c => c.Id));
        Assert.Equal("API v2", components[1].DisplayName);
        Assert.False(components[0].Enabled);
        Assert.Equal([new ComponentSource("api", ComponentSourceKinds.Manual, "m")], await store.ListSourcesAsync(ct));
    }

    [Fact]
    public async Task Override_is_stored_with_its_actor_and_gets_an_id()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var store = new PostgresStatusComponentStore(db.DataSource);
        await SeedComponentsAsync(store, ct, "api");

        var saved = await store.AddOverrideAsync(new ComponentOverride(0, "api", ComponentState.Degraded, "slow", _staff, _t0.AddHours(1), _t0), ct);

        Assert.True(saved.Id > 0);
        var listed = Assert.Single(await store.ListOverridesAsync(ct));
        Assert.Equal(saved, listed);
        Assert.Equal(_staff, listed.Actor);
    }

    [Fact]
    public async Task Sample_is_idempotent_by_component_and_bucket_and_the_first_wins()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var store = new PostgresStatusComponentStore(db.DataSource);

        await store.AppendSampleAsync(new ComponentSample("api", _t0, ComponentState.Operational), ct);
        await store.AppendSampleAsync(new ComponentSample("api", _t0, ComponentState.Outage), ct);
        await store.AppendSampleAsync(new ComponentSample("api", _t0.AddMinutes(1), ComponentState.Degraded), ct);

        var samples = await store.ListSamplesAsync(_t0, ct);
        Assert.Equal([ComponentState.Operational, ComponentState.Degraded], samples.Select(s => s.State));
    }

    [Fact]
    public async Task Prune_removes_only_samples_before_the_cutoff()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var store = new PostgresStatusComponentStore(db.DataSource);
        await store.AppendSampleAsync(new ComponentSample("api", _t0, ComponentState.Operational), ct);
        await store.AppendSampleAsync(new ComponentSample("api", _t0.AddMinutes(5), ComponentState.Operational), ct);

        await store.PruneSamplesAsync(_t0.AddMinutes(1), ct);

        var left = Assert.Single(await store.ListSamplesAsync(_t0.AddDays(-1), ct));
        Assert.Equal(_t0.AddMinutes(5), left.Bucket);
    }

    [Fact]
    public async Task Incident_round_trips_with_components_and_replaces_them_on_save()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        await SeedComponentsAsync(new PostgresStatusComponentStore(db.DataSource), ct, "api", "web");
        var store = new PostgresStatusIncidentStore(db.DataSource);
        var id = Guid.NewGuid();
        var incident = new StatusIncident(
            id, "Slow API", IncidentPhase.Investigating, IncidentImpact.Minor, IncidentState.Draft, IncidentOrigin.KodoSuggestion,
            "kodo-1", _staff, _t0, null, null, ["api", "web"]);

        await store.SaveIncidentAsync(incident, ct);
        var published = incident with { State = IncidentState.Published, PublishedAt = _t0.AddMinutes(3), ComponentIds = ["web"] };
        await store.SaveIncidentAsync(published, ct);

        var read = await store.GetIncidentAsync(id, ct);
        Assert.NotNull(read);
        Assert.Equal(published with { ComponentIds = [] }, read with { ComponentIds = [] });
        Assert.Equal(["web"], read.ComponentIds);
        Assert.Equal(id, Assert.Single(await store.ListIncidentsAsync(ct)).Id);
        Assert.Null(await store.GetIncidentAsync(Guid.NewGuid(), ct));
    }

    [Fact]
    public async Task Update_revisions_are_append_only_and_a_duplicate_is_refused()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var store = new PostgresStatusIncidentStore(db.DataSource);
        var id = Guid.NewGuid();
        await store.SaveIncidentAsync(new StatusIncident(id, "T", IncidentPhase.Investigating, IncidentImpact.Minor, IncidentState.Draft, IncidentOrigin.User, null, _staff, _t0, null, null, []), ct);
        var first = Update(id, 1, 1, "first");

        await store.AppendUpdateAsync(first, ct);
        await store.AppendUpdateAsync(Update(id, 1, 2, "first, edited"), ct);
        await store.AppendUpdateAsync(Update(id, 2, 1, "second"), ct);

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await store.AppendUpdateAsync(first with { Message = "tampered" }, ct));
        var all = await store.ListUpdatesAsync(id, ct);
        Assert.Equal([(1, 1), (1, 2), (2, 1)], all.Select(u => (u.Seq, u.Revision)));
        Assert.Equal("first", all[0].Message);
        Assert.Equal(first, all[0]);
    }

    [Fact]
    public async Task Set_update_state_changes_only_the_state_and_an_unknown_revision_is_refused()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var store = new PostgresStatusIncidentStore(db.DataSource);
        var id = Guid.NewGuid();
        await store.SaveIncidentAsync(new StatusIncident(id, "T", IncidentPhase.Investigating, IncidentImpact.Minor, IncidentState.Draft, IncidentOrigin.User, null, _staff, _t0, null, null, []), ct);
        var update = Update(id, 1, 1, "text");
        await store.AppendUpdateAsync(update, ct);

        await store.SetUpdateStateAsync(id, 1, 1, UpdateState.Redacted, ct);

        var stored = Assert.Single(await store.ListUpdatesAsync(id, ct));
        Assert.Equal(update with { State = UpdateState.Redacted }, stored);
        await Assert.ThrowsAsync<KeyNotFoundException>(async () => await store.SetUpdateStateAsync(id, 9, 1, UpdateState.Published, ct));
    }

    [Fact]
    public async Task Maintenance_round_trips_with_components_and_a_window_that_ends_before_it_starts_is_refused()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        await SeedComponentsAsync(new PostgresStatusComponentStore(db.DataSource), ct, "api");
        var store = new PostgresStatusIncidentStore(db.DataSource);
        var window = new StatusMaintenance(Guid.NewGuid(), "Upgrade", _t0, _t0.AddHours(1), ["api"], MaintenanceState.Published, _staff);

        await store.SaveMaintenanceAsync(window, ct);
        await store.SaveMaintenanceAsync(window with { State = MaintenanceState.Cancelled }, ct);

        var read = await store.GetMaintenanceAsync(window.Id, ct);
        Assert.NotNull(read);
        Assert.Equal(window with { State = MaintenanceState.Cancelled, ComponentIds = [] }, read with { ComponentIds = [] });
        Assert.Equal(["api"], read.ComponentIds);
        Assert.Single(await store.ListMaintenanceAsync(ct));
        await Assert.ThrowsAsync<PostgresException>(async () =>
            await store.SaveMaintenanceAsync(window with { Id = Guid.NewGuid(), EndsAt = _t0.AddHours(-1) }, ct));
    }

    [Fact]
    public async Task Snapshot_and_sink_state_round_trip_and_the_last_snapshot_is_the_newest()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var store = new PostgresStatusSnapshotStore(db.DataSource);
        Assert.Null(await store.LastSnapshotAsync(ct));
        Assert.Null(await store.GetSinkStateAsync("fs", ct));
        var older = new SnapshotRecord(Guid.NewGuid(), _t0, _t0.AddMinutes(10), new string('a', 64), null);
        var newer = new SnapshotRecord(Guid.NewGuid(), _t0.AddMinutes(1), _t0.AddMinutes(11), new string('b', 64), [1, 2, 3]);

        await store.SaveSnapshotAsync(newer, ct);
        await store.SaveSnapshotAsync(older, ct);
        var sink = new SinkState("fs", newer.BundleId, _t0, 2, "io");
        await store.SaveSinkStateAsync(sink, ct);
        await store.SaveSinkStateAsync(sink with { ConsecutiveFailures = 0, LastErrorCode = null }, ct);

        Assert.Equal(newer, await store.LastSnapshotAsync(ct), new SnapshotComparer());
        Assert.Equal(sink with { ConsecutiveFailures = 0, LastErrorCode = null }, await store.GetSinkStateAsync("fs", ct));
    }

    [Fact]
    public async Task Migration_reruns_as_a_no_op_and_the_schema_refuses_an_unknown_incident_state()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);

        await MigrateAsync(db.DataSource, ct);

        await using var count = db.DataSource.CreateCommand("SELECT count(*) FROM schema_migrations WHERE namespace = 'status_incidents' AND version = 1");
        Assert.Equal(1L, await count.ExecuteScalarAsync(ct));
        await using var bad = db.DataSource.CreateCommand(
            "INSERT INTO status_incident (id, title, phase, impact, state, origin, created_by, created_at) " +
            "VALUES (gen_random_uuid(), 't', 'investigating', 'minor', 'bogus', 'user', 'user:x', now())");
        await Assert.ThrowsAsync<PostgresException>(async () => await bad.ExecuteNonQueryAsync(ct));
    }

    private static IncidentUpdate Update(Guid id, int seq, int revision, string text) =>
        new(id, seq, revision, IncidentPhase.Investigating, text, UpdateState.Draft, _staff, _t0, new string('c', 64));

    /// <summary>Snapshot records hold a byte array, which a record compares by reference, so compare its content.</summary>
    private sealed class SnapshotComparer : IEqualityComparer<SnapshotRecord?>
    {
        public bool Equals(SnapshotRecord? x, SnapshotRecord? y) =>
            x is not null && y is not null && x.BundleId == y.BundleId && x.GeneratedAt == y.GeneratedAt && x.ValidUntil == y.ValidUntil
            && x.ContentHash == y.ContentHash && (x.Signature ?? []).AsSpan().SequenceEqual(y.Signature ?? []);

        public int GetHashCode(SnapshotRecord? obj) => obj?.BundleId.GetHashCode() ?? 0;
    }
}
