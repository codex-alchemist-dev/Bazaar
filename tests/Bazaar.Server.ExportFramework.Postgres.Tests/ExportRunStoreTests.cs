using Bazaar.Server.Data.Migrations;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Npgsql;

namespace Bazaar.Server.ExportFramework.Postgres.Tests;

/// <summary>The contract against the process-local store the framework ships. Runs everywhere.</summary>
public sealed class ProcessExportRunStoreContractTests : ExportRunStoreContract
{
    protected override Task<RunStoreHandle> OpenAsync(CancellationToken ct) =>
        Task.FromResult(new RunStoreHandle(new ProcessExportRunStore(), () => ValueTask.CompletedTask));
}

/// <summary>
/// The contract against PostgreSQL. The server comes from <c>BAZAAR_TEST_PG</c>, or a Testcontainers container when it is unset
/// (<see cref="PgSource"/>). Each test gets its own database, migrated with the export_framework namespace only. The tests skip
/// on a Windows host with no test PostgreSQL, as the other Postgres test projects do.
/// </summary>
public sealed class PostgresExportRunStoreContractTests : ExportRunStoreContract
{
    protected override async Task<RunStoreHandle> OpenAsync(CancellationToken ct)
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var db = await PgTestDatabase.CreateAsync("export", MigrateAsync, ct);
        return new RunStoreHandle(new PostgresExportRunStore(db.DataSource), () => db.DisposeAsync());
    }

    internal static async Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct) =>
        await new MigrationRunner(dataSource).MigrateAsync(
            new EmbeddedMigrationSource(typeof(ExportFrameworkComponent).Assembly), MigrateCommand.CurrentProvider(), ct);
}

/// <summary>The table itself: the migration can run again, and the table rules refuse what the store must never write.</summary>
public sealed class PostgresExportRunSchemaTests
{
    [Fact]
    public async Task Migration_reruns_as_a_no_op()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("export", PostgresExportRunStoreContractTests.MigrateAsync, ct);

        await PostgresExportRunStoreContractTests.MigrateAsync(db.DataSource, ct);

        await using var cmd = db.DataSource.CreateCommand(
            "SELECT count(*) FROM schema_migrations WHERE namespace = 'export_framework' AND version = 1 AND name = 'export_run'");
        Assert.Equal(1L, await cmd.ExecuteScalarAsync(ct));
    }

    [Fact]
    public async Task An_unknown_state_is_refused_by_the_table()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("export", PostgresExportRunStoreContractTests.MigrateAsync, ct);

        await using var cmd = db.DataSource.CreateCommand(
            "INSERT INTO export_run (run_id, provider_id, format_ver, requester, scope_kind, state) " +
            "VALUES (gen_random_uuid(), 'jsonl.v1', '1', 'user:owner', 'instance', 'bogus')");

        await Assert.ThrowsAsync<PostgresException>(async () => await cmd.ExecuteNonQueryAsync(ct));
    }

    [Fact]
    public async Task A_stored_row_without_a_media_type_reads_with_the_default()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("export", PostgresExportRunStoreContractTests.MigrateAsync, ct);
        var id = Guid.NewGuid();
        await using (var cmd = db.DataSource.CreateCommand(
            "INSERT INTO export_run (run_id, provider_id, format_ver, requester, scope_kind, state, files) VALUES ($1, 'jsonl.v1', '1', 'user:owner', 'instance', 'complete', " +
            "'[{\"path\":\"a.jsonl\",\"sha256\":\"" + new string('c', 64) + "\",\"bytes\":3}]'::jsonb)"))
        {
            cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
            await cmd.ExecuteNonQueryAsync(ct);
        }

        var run = await new PostgresExportRunStore(db.DataSource).GetAsync(id, ct);

        var file = Assert.Single(run!.Files);
        Assert.Equal("application/octet-stream", file.MediaType);
        Assert.Equal(3, file.Bytes);
    }
}
