using Bazaar.Server.Data.Migrations;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Npgsql;
using static Bazaar.Server.Reimport.Postgres.Tests.ReimportStoreContract;

namespace Bazaar.Server.Reimport.Postgres.Tests;

/// <summary>The in-memory stores meet the contract, so the contract is the shared definition of "correct".</summary>
public sealed class InMemoryStoreTests : ReimportStoreContract
{
    protected override Task<StoreHandle> OpenAsync(CancellationToken ct) =>
        Task.FromResult(new StoreHandle(new InMemorySnapshotStore(), new InMemoryReimportSessionStore(), () => ValueTask.CompletedTask));
}

/// <summary>
/// Runs the contract against PostgreSQL. The server comes from <c>BAZAAR_TEST_PG</c>, or a Testcontainers container when it is unset
/// (<see cref="PgSource"/>). Each test gets its own database, migrated with the base module's <c>reimport</c> namespace.
/// </summary>
public sealed class PostgresStoreTests : ReimportStoreContract
{
    protected override async Task<StoreHandle> OpenAsync(CancellationToken ct)
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var db = await PgTestDatabase.CreateAsync("reimport", MigrateAsync, ct);
        return new StoreHandle(new PostgresSnapshotStore(db.DataSource), new PostgresReimportSessionStore(db.DataSource), () => db.DisposeAsync());
    }

    internal static async Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct) =>
        await new MigrationRunner(dataSource).MigrateAsync(
            new EmbeddedMigrationSource(typeof(ReimportComponent).Assembly), MigrateCommand.CurrentProvider(), ct);
}

/// <summary>What only the database enforces: write-once bases, the foreign keys and the migration itself.</summary>
public sealed class PostgresSchemaTests
{
    [Fact]
    public async Task A_snapshot_is_write_once()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("reimport", PostgresStoreTests.MigrateAsync, ct);
        var store = new PostgresSnapshotStore(db.DataSource);
        var snapshot = Snapshot();
        await store.PutAsync(snapshot, ct);

        await Assert.ThrowsAsync<PostgresException>(async () => await store.PutAsync(snapshot with { TokenId = Guid.NewGuid() }, ct));
        await Assert.ThrowsAsync<PostgresException>(async () => await store.PutAsync(Snapshot(token: snapshot.TokenId), ct));

        var read = await store.GetByTokenAsync(snapshot.TokenId!.Value, ct);
        Assert.Equal(snapshot.SnapshotId, read!.SnapshotId);
        Assert.Equal(2, read.Items.Count);
    }

    [Fact]
    public async Task A_failed_item_insert_rolls_the_whole_snapshot_back()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("reimport", PostgresStoreTests.MigrateAsync, ct);
        var store = new PostgresSnapshotStore(db.DataSource);
        var twice = new SnapshotItem("kanban_task", "t-1", "v1", new Dictionary<string, string?> { ["a"] = "b" });
        var snapshot = Snapshot() with { Items = [twice, twice] };

        await Assert.ThrowsAsync<PostgresException>(async () => await store.PutAsync(snapshot, ct));

        Assert.Null(await store.GetByTokenAsync(snapshot.TokenId!.Value, ct));
    }

    [Fact]
    public async Task A_snapshot_without_a_token_is_stored_but_cannot_be_found_by_one()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("reimport", PostgresStoreTests.MigrateAsync, ct);
        var store = new PostgresSnapshotStore(db.DataSource);

        await store.PutAsync(Snapshot() with { TokenId = null, SourceKind = "import-job" }, ct);

        await using var count = db.DataSource.CreateCommand("SELECT count(*) FROM reimport_snapshot WHERE token_id IS NULL AND source_kind = 'import-job'");
        Assert.Equal(1L, await count.ExecuteScalarAsync(ct));
    }

    [Fact]
    public async Task A_conflict_for_an_unknown_session_is_refused()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("reimport", PostgresStoreTests.MigrateAsync, ct);
        var store = new PostgresReimportSessionStore(db.DataSource);

        await Assert.ThrowsAsync<PostgresException>(async () => await store.SaveConflictsAsync([Conflict(Guid.NewGuid(), "title")], ct));
    }

    [Fact]
    public async Task A_session_for_an_unknown_snapshot_is_refused()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("reimport", PostgresStoreTests.MigrateAsync, ct);
        var store = new PostgresReimportSessionStore(db.DataSource);

        await Assert.ThrowsAsync<PostgresException>(async () => await store.SaveSessionAsync(Session(Guid.NewGuid()), ct));
    }

    [Fact]
    public async Task One_conflict_per_session_target_and_field()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("reimport", PostgresStoreTests.MigrateAsync, ct);
        var store = new PostgresReimportSessionStore(db.DataSource);
        var session = Session(null);
        await store.SaveSessionAsync(session, ct);
        await store.SaveConflictsAsync([Conflict(session.SessionId, "title")], ct);

        await Assert.ThrowsAsync<PostgresException>(async () => await store.SaveConflictsAsync([Conflict(session.SessionId, "title")], ct));
        Assert.Single(await store.ListConflictsAsync(session.SessionId, ct));
    }

    [Fact]
    public async Task The_migration_runs_again_as_a_no_op()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("reimport", PostgresStoreTests.MigrateAsync, ct);

        await PostgresStoreTests.MigrateAsync(db.DataSource, ct);

        await using var cmd = db.DataSource.CreateCommand("SELECT count(*) FROM schema_migrations WHERE namespace = 'reimport'");
        Assert.Equal(4L, await cmd.ExecuteScalarAsync(ct));
    }
}
