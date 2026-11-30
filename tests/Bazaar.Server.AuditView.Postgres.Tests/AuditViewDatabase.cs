using Bazaar.Server.Data.Migrations;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Npgsql;

namespace Bazaar.Server.AuditView.Postgres.Tests;

/// <summary>
/// A migrated test database holding the chain only (common 0004, which creates <c>audit_log</c> and the runtime role). Narrow on purpose,
/// so it runs on a plain PostgreSQL. Sinks and checkpoints are not needed to read the viewer's source.
/// </summary>
internal static class AuditViewDatabase
{
    public const string Skip = "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.";

    public static Task<PgTestDatabase> CreateAsync(CancellationToken ct) => PgTestDatabase.CreateAsync("auditview", MigrateAsync, ct);

    private static Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct) =>
        new MigrationRunner(dataSource).MigrateAsync(
            new ChainOnly(new EmbeddedMigrationSource(typeof(Bazaar.Server.Sql.SqlAssembly).Assembly)),
            MigrateCommand.CurrentProvider(),
            ct);

    /// <summary>Only common 0004, the migration that creates <c>audit_log</c>.</summary>
    private sealed class ChainOnly(IMigrationSource inner) : IMigrationSource
    {
        public IReadOnlyList<string> Namespaces() => [BazaarMigrationNamespaces.Common];

        public IReadOnlyList<MigrationFile> Load(string ns) => ns == BazaarMigrationNamespaces.Common
            ? [.. inner.Load(ns).Where(f => f.Version == 4)]
            : [];
    }
}
