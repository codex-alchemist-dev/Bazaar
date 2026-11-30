using Bazaar.Server.Data.Migrations;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Npgsql;

namespace Bazaar.Server.SleepWake.Postgres.Tests;

/// <summary>
/// A test database migrated with the <c>sleep_wake</c> files the base module embeds (the very SQL that ships). The server comes from
/// <c>BAZAAR_TEST_PG</c> or a Testcontainers container (<see cref="PgSource"/>).
/// </summary>
internal static class SleepWakeDatabase
{
    public static async Task<PgTestDatabase> OpenAsync(CancellationToken ct)
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        return await PgTestDatabase.CreateAsync("sleepwake", MigrateAsync, ct);
    }

    private static async Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct) =>
        await new MigrationRunner(dataSource).MigrateAsync(
            new EmbeddedMigrationSource(typeof(SleepCoordinator).Assembly), MigrateCommand.CurrentProvider(), ct);
}
