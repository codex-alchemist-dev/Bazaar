using Bazaar.Server.Data.Migrations;
using Bazaar.Server.DeviceEnrolment.Postgres;
using Bazaar.Server.OwnerRecovery.Postgres;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Npgsql;

namespace Bazaar.Server.OwnerRecovery.EndToEnd.Tests;

/// <summary>A database with the remote namespace's first file, the enrolment file and the owner recovery file (same set as the Postgres tests).</summary>
internal static class RecoveryDb
{
    public const string SkipReason = "BAZAAR_TEST_PG is not set: no PostgreSQL to run the recovery stores against.";

    public static bool Unavailable => PgSource.IsUnsupportedHost;

    public static Task<PgTestDatabase> CreateAsync(CancellationToken ct) => PgTestDatabase.CreateAsync("recove2e", MigrateAsync, ct);

    private static async Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct)
    {
        var remote = new EmbeddedMigrationSource(typeof(Bazaar.Server.Sql.SqlAssembly).Assembly).Load("remote").Single(f => f.Version == 1);
        foreach (var sql in new[]
        {
            remote.Sql,
            ReadResource(typeof(PostgresEnrolmentStore).Assembly, "Bazaar.Server.DeviceEnrolment.Postgres.Sql.components.device_enrolment.0001_enrolment.sql"),
            ReadResource(typeof(PostgresRecoveryCaseStore).Assembly, "Bazaar.Server.OwnerRecovery.Postgres.Sql.components.owner_recovery_postgres.0001_owner_recovery.sql"),
            ReadResource(typeof(PostgresRecoveryCaseStore).Assembly, "Bazaar.Server.OwnerRecovery.Postgres.Sql.components.owner_recovery_postgres.0002_owner_recovery_event_seal.sql"),
        })
        {
            await using var cmd = dataSource.CreateCommand(sql);
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    private static string ReadResource(System.Reflection.Assembly assembly, string name)
    {
        using var stream = assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException(name + " is not embedded.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
