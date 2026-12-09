using Bazaar.Degradation;
using Bazaar.Server.Components.Backup.Jobs;
using Bazaar.Server.Data.Migrations;
using Bazaar.Testing.Postgres;
using Cdax.Backup;
using Cdax.Database;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Components.Backup.Postgres.Tests;

/// <summary>The migration as embedded in the assembly (no database needed).</summary>
public class BackupRunMigrationTests
{
    private static readonly EmbeddedMigrationSource _source = new(typeof(PostgresBackupRunLog).Assembly);

    [Fact]
    public void Backup_namespace_holds_migration_0001_backup_run()
    {
        Assert.Contains("backup", _source.Namespaces());
        var file = Assert.Single(_source.Load("backup"), f => f.Version == 1);
        Assert.Equal("backup_run", file.Name);
        Assert.Contains("CREATE TABLE backup_run (", file.Sql);
    }

    [Fact]
    public void The_migration_stays_out_of_the_frozen_common_namespace()
    {
        Assert.Empty(_source.Load(MigrationRunner.Common));
    }
}

/// <summary>The registration: with a database the Postgres log wins whichever component registers first; without one the refusing stand-in stays.</summary>
public class BackupRunLogRegistrationTests
{
    private static ServiceProvider Build(bool withDatabase, bool providerFirst)
    {
        var services = new ServiceCollection();
        if (withDatabase)
            services.AddSingleton(NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=unused;Timeout=1"));
        if (providerFirst)
            services.AddBazaarBackupPostgres();
        new BackupComponent().AddServices(services, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        if (!providerFirst)
            services.AddBazaarBackupPostgres();
        return services.BuildServiceProvider();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void With_a_database_the_postgres_log_wins_in_either_registration_order(bool providerFirst)
    {
        using var provider = Build(withDatabase: true, providerFirst);

        Assert.IsType<PostgresBackupRunLog>(provider.GetRequiredService<IBackupRunLog>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Without_a_database_the_run_log_refuses_to_record_and_reads_nothing(bool providerFirst)
    {
        using var provider = Build(withDatabase: false, providerFirst);
        var log = provider.GetRequiredService<IBackupRunLog>();

        Assert.IsType<UnavailableBackupRunLog>(log);
        Assert.Throws<PartUnavailableException>(() => log.Record(Run(Guid.NewGuid(), BackupState.Running, DateTimeOffset.UnixEpoch)));
        Assert.Empty(log.Recent(10));
    }

    internal static BackupRun Run(Guid id, BackupState state, DateTimeOffset started) =>
        new(id, BackupKind.BaseBackup, state, started, state == BackupState.Running ? null : started.AddMinutes(1), 0, null, null);
}

/// <summary>
/// The log against PostgreSQL. The server comes from <c>BAZAAR_TEST_PG</c>, or a Testcontainers container when it is unset
/// (<see cref="PgSource"/>); on Windows without <c>BAZAAR_TEST_PG</c> the tests skip. Each test gets its own database.
/// </summary>
public class PostgresBackupRunLogTests
{
    private static readonly DateTimeOffset _t0 = new(2026, 12, 10, 3, 0, 0, TimeSpan.Zero);

    private static async Task<PgTestDatabase> OpenAsync(CancellationToken ct)
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        return await PgTestDatabase.CreateAsync("backup", MigrateAsync, ct);
    }

    private static async Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct) =>
        await new MigrationRunner(dataSource).MigrateAsync(
            new EmbeddedMigrationSource(typeof(PostgresBackupRunLog).Assembly), MigrateCommand.CurrentProvider(), ct);

    [Fact]
    public async Task A_recorded_run_is_still_there_for_a_new_log_over_the_same_database()
    {
        await using var db = await OpenAsync(TestContext.Current.CancellationToken);
        var id = Guid.NewGuid();
        var run = new BackupRun(id, BackupKind.Offsite, BackupState.Succeeded, _t0, _t0.AddMinutes(2), 4096, "set-1", "snapshot abc");
        new PostgresBackupRunLog(db.DataSource).Record(run);

        // A restart: a new log object, the same rows.
        var read = Assert.Single(new PostgresBackupRunLog(db.DataSource).Recent(10));

        Assert.Equal(run, read);
    }

    [Fact]
    public async Task A_run_written_as_running_is_updated_in_place_when_it_ends()
    {
        await using var db = await OpenAsync(TestContext.Current.CancellationToken);
        var log = new PostgresBackupRunLog(db.DataSource);
        var id = Guid.NewGuid();

        log.Record(BackupRunLogRegistrationTests.Run(id, BackupState.Running, _t0));
        log.Record(new BackupRun(id, BackupKind.BaseBackup, BackupState.Failed, _t0, _t0.AddMinutes(1), 0, null, "IOException"));

        var read = Assert.Single(log.Recent(10));
        Assert.Equal(BackupState.Failed, read.State);
        Assert.Equal("IOException", read.Detail);
    }

    [Fact]
    public async Task Recent_returns_the_newest_runs_first_and_no_more_than_asked()
    {
        await using var db = await OpenAsync(TestContext.Current.CancellationToken);
        var log = new PostgresBackupRunLog(db.DataSource);
        var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        for (var i = 0; i < ids.Length; i++)
            log.Record(BackupRunLogRegistrationTests.Run(ids[i], BackupState.Succeeded, _t0.AddHours(i)));

        var recent = log.Recent(3);

        Assert.Equal([ids[3], ids[2], ids[1]], recent.Select(r => r.RunId).ToArray());
        Assert.Empty(log.Recent(0));
    }
}
