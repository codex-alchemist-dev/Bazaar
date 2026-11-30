using Bazaar.Server.Data.Migrations;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Npgsql;
using static Bazaar.Server.Narrative.Postgres.Tests.NarrativeStoreContract;

namespace Bazaar.Server.Narrative.Postgres.Tests;

/// <summary>The in-process store meets the contract, so the contract is the shared definition of "correct".</summary>
public sealed class InProcessStoreTests : NarrativeStoreContract
{
    protected override Task<StoreHandle> OpenAsync(CancellationToken ct) =>
        Task.FromResult(new StoreHandle(new InProcessNarrativeStore(), () => ValueTask.CompletedTask));
}

/// <summary>
/// Runs the contract against PostgreSQL. The server comes from <c>BAZAAR_TEST_PG</c>, or a Testcontainers container when it is unset
/// (<see cref="PgSource"/>). Each test gets its own database, migrated with the base module's <c>narrative</c> namespace.
/// </summary>
public sealed class PostgresStoreTests : NarrativeStoreContract
{
    protected override async Task<StoreHandle> OpenAsync(CancellationToken ct)
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var db = await PgTestDatabase.CreateAsync("narrative", MigrateAsync, ct);
        return new StoreHandle(new PostgresNarrativeStore(db.DataSource), () => db.DisposeAsync());
    }

    internal static async Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct) =>
        await new MigrationRunner(dataSource).MigrateAsync(
            new EmbeddedMigrationSource(typeof(NarrativeComponent).Assembly), MigrateCommand.CurrentProvider(), ct);
}

/// <summary>What only the database enforces: no replacement of a line, equal-time order, and the migration itself.</summary>
public sealed class PostgresSchemaTests
{
    [Fact]
    public async Task An_event_id_that_exists_is_refused_and_the_first_line_stays()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("narrative", PostgresStoreTests.MigrateAsync, ct);
        var store = new PostgresNarrativeStore(db.DataSource);
        var evt = Event("reimport.commit", new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
        await store.AppendAsync(evt, ct);

        await Assert.ThrowsAsync<PostgresException>(async () => await store.AppendAsync(evt with { Summary = "replaced" }, ct));

        var read = new List<NarrativeEvent>();
        await foreach (var line in store.ReadAsync("kanban_task", "t-1", ct))
        {
            read.Add(line);
        }

        Assert.Equal("line for reimport.commit", Assert.Single(read).Summary);
    }

    [Fact]
    public async Task Lines_with_the_same_time_read_back_in_append_order()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("narrative", PostgresStoreTests.MigrateAsync, ct);
        var store = new PostgresNarrativeStore(db.DataSource);
        var at = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
        var stages = Enumerable.Range(0, 20).Select(i => "stage-" + i.ToString("D2", System.Globalization.CultureInfo.InvariantCulture)).ToList();
        foreach (var stage in stages)
        {
            await store.AppendAsync(Event(stage, at), ct);
        }

        var read = new List<string>();
        await foreach (var line in store.ReadAsync("kanban_task", "t-1", ct))
        {
            read.Add(line.Stage);
        }

        Assert.Equal(stages, read);
    }

    [Fact]
    public async Task The_migration_runs_again_as_a_no_op()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("narrative", PostgresStoreTests.MigrateAsync, ct);

        await PostgresStoreTests.MigrateAsync(db.DataSource, ct);

        await using var cmd = db.DataSource.CreateCommand("SELECT count(*) FROM schema_migrations WHERE namespace = 'narrative'");
        Assert.Equal(1L, await cmd.ExecuteScalarAsync(ct));
    }
}
