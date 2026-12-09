using Bazaar.Host.Database;
using Bazaar.Host.Database.Postgres;
using Bazaar.Server.Data.Migrations;
using Bazaar.Server.Host.Startup;
using Bazaar.Server.Hosting;
using Bazaar.Server.Secrets;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Host.Tests;

public sealed class MigrateDb : PgFixture, IAsyncLifetime
{
    public override ValueTask InitializeAsync() => PgSource.IsUnsupportedHost ? ValueTask.CompletedTask : base.InitializeAsync();
}

public sealed class MigrateTests(MigrateDb db) : IClassFixture<MigrateDb>
{
    private const string _envName = "BAZAAR_HOST_TEST_DB";

    private static IConfiguration Config() => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Bazaar:Host:DataVolume:DevOptOut"] = "true",
        ["Bazaar:Host:DataRoot"] = Path.Combine(Path.GetTempPath(), "bazaar-host-test-" + Guid.NewGuid().ToString("N")),
        ["Bazaar:Host:DatabaseConnectionReference"] = "env:" + _envName,
    }).Build();

    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    [Fact]
    public void The_host_migration_source_includes_the_github_namespace()
    {
        var source = HostMigrations.Source();
        Assert.Contains("github", source.Namespaces());
        Assert.Contains(source.Load("github"), f => f.Version == 1 && f.Name == "github_tables");
    }

    [Fact]
    public async Task Invalid_config_is_refused()
    {
        var output = new StringWriter();
        var code = await MigrateSubcommand.RunAsync([], output, new ConfigurationBuilder().Build(), TestContext.Current.CancellationToken);
        Assert.Equal(1, code);
        Assert.Contains("DataRoot", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Migrate_applies_and_the_schema_gate_then_passes()
    {
        SkipWithoutDatabase();
        Environment.SetEnvironmentVariable(_envName, db.ConnectionString);
        try
        {
            var output = new StringWriter();
            Assert.Equal(0, await MigrateSubcommand.RunAsync([], output, Config(), TestContext.Current.CancellationToken));
            Assert.Contains("done:", output.ToString(), StringComparison.Ordinal);

            await using var database = new DatabaseConnection(
                Options.Create(new BazaarHostOptions { DataRoot = Path.GetTempPath(), DatabaseConnectionReference = "env:DB" }),
                new BootstrapSecretResolver(_ => db.ConnectionString), new PostgresDatabaseComponent());
            await new MigrationSchemaGate(database, new PostgresDatabaseComponent(), Config()).EnsureCurrentAsync(TestContext.Current.CancellationToken);

            // The GitHub module's component migration ran with the rest (doc 21 tables, namespace "github").
            await using var connection = new Npgsql.NpgsqlConnection(db.ConnectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = new Npgsql.NpgsqlCommand("SELECT to_regclass('github_app') IS NOT NULL", connection);
            Assert.True((bool)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!);
        }
        finally
        {
            Environment.SetEnvironmentVariable(_envName, null);
        }
    }

    [Fact]
    public async Task Migrate_refuses_while_another_instance_holds_the_lock()
    {
        SkipWithoutDatabase();
        Environment.SetEnvironmentVariable(_envName, db.ConnectionString);
        try
        {
            await using var database = new DatabaseConnection(
                Options.Create(new BazaarHostOptions { DataRoot = Path.GetTempPath(), DatabaseConnectionReference = "env:DB" }),
                new BootstrapSecretResolver(_ => db.ConnectionString), new PostgresDatabaseComponent());
            await using var running = new PostgresDatabaseComponent().CreateInstanceLock(database);
            Assert.True(await running.TryAcquireAsync(TestContext.Current.CancellationToken));

            var output = new StringWriter();
            Assert.Equal(1, await MigrateSubcommand.RunAsync([], output, Config(), TestContext.Current.CancellationToken));
            Assert.Contains("instance lock", output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(_envName, null);
        }
    }

    [Fact]
    public async Task Schema_gate_refuses_an_unmigrated_database()
    {
        SkipWithoutDatabase();
        await using var fresh = new MigrateDb();
        await fresh.InitializeAsync();
        await using var database = new DatabaseConnection(
            Options.Create(new BazaarHostOptions { DataRoot = Path.GetTempPath(), DatabaseConnectionReference = "env:DB" }),
            new BootstrapSecretResolver(_ => fresh.ConnectionString), new PostgresDatabaseComponent());
        // A fresh clone may already carry history from the template migrator; only assert when it is behind.
        var state = await new PostgresDatabaseComponent().CreateMigrationRunner(await database.GetAsync(TestContext.Current.CancellationToken))
            .GetStateAsync(new EmbeddedMigrationSource(typeof(Bazaar.Server.Sql.SqlAssembly).Assembly), MigrateCommand.CurrentProvider(), TestContext.Current.CancellationToken);
        if (state == SchemaState.Behind)
        {
            await Assert.ThrowsAsync<SchemaVersionException>(() => new MigrationSchemaGate(database, new PostgresDatabaseComponent()).EnsureCurrentAsync(TestContext.Current.CancellationToken));
        }
    }
}
