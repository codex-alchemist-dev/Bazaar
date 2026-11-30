using Bazaar.Server.Data.Migrations;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Npgsql;

namespace Bazaar.Server.ArchiveSync.Postgres.Tests;

/// <summary>The in-memory stores meet the contract, so the contract is the shared definition of "correct".</summary>
public sealed class InMemoryStoreTests : ArchiveStoreContract
{
    protected override Task<StoreHandle> OpenAsync(CancellationToken ct) => Task.FromResult(new StoreHandle(
        new InMemoryArchiveTargetStore(), new InMemorySyncCursorStore(), new InMemoryArchiveManifestStore(), new InMemoryArchiveSnapshotMap(),
        () => ValueTask.CompletedTask));
}

/// <summary>
/// Runs the contract against PostgreSQL. The server comes from <c>BAZAAR_TEST_PG</c>, or a Testcontainers container when it is unset
/// (<see cref="PgSource"/>). Each test gets its own database, migrated with the base module's <c>archive_sync</c> namespace.
/// </summary>
public sealed class PostgresStoreTests : ArchiveStoreContract
{
    protected override async Task<StoreHandle> OpenAsync(CancellationToken ct)
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var db = await PgTestDatabase.CreateAsync("archive_sync", MigrateAsync, ct);
        return new StoreHandle(
            new PostgresArchiveTargetStore(db.DataSource), new PostgresSyncCursorStore(db.DataSource), new PostgresArchiveManifestStore(db.DataSource),
            new PostgresArchiveSnapshotMap(db.DataSource), () => db.DisposeAsync());
    }

    internal static async Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct) =>
        await new MigrationRunner(dataSource).MigrateAsync(
            new EmbeddedMigrationSource(typeof(ArchiveSyncComponent).Assembly), MigrateCommand.CurrentProvider(), ct);
}

/// <summary>What only the database enforces: the foreign keys to the target row, and the migration itself.</summary>
public sealed class PostgresSchemaTests
{
    private static readonly DateTimeOffset _t0 = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_cursor_for_an_unknown_target_is_refused()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("archive_sync", PostgresStoreTests.MigrateAsync, ct);
        var cursors = new PostgresSyncCursorStore(db.DataSource);

        await Assert.ThrowsAsync<PostgresException>(async () => await cursors.AdvanceAsync(new SyncCursor("ghost", "wal", "1", _t0), ct));
        Assert.Null(await cursors.GetAsync("ghost", "wal", ct));
    }

    [Fact]
    public async Task A_manifest_entry_for_an_unknown_target_is_refused()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("archive_sync", PostgresStoreTests.MigrateAsync, ct);
        var manifests = new PostgresArchiveManifestStore(db.DataSource);

        await Assert.ThrowsAsync<PostgresException>(async () => await manifests.UpsertAsync(new ManifestEntry("ghost", "k", "aa", _t0), ct));
    }

    [Fact]
    public async Task The_migration_runs_again_as_a_no_op()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("archive_sync", PostgresStoreTests.MigrateAsync, ct);

        await PostgresStoreTests.MigrateAsync(db.DataSource, ct);

        await using var cmd = db.DataSource.CreateCommand("SELECT count(*) FROM schema_migrations WHERE namespace = 'archive_sync'");
        Assert.Equal(1L, await cmd.ExecuteScalarAsync(ct));
    }
}
