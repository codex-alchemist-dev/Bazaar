using Bazaar.Server.Data.Migrations;
using Bazaar.Testing.Postgres;
using Cdax.Database;

namespace Bazaar.Server.Tests.Ryusei;

/// <summary>
/// A per-class database with only what the Orrery tables need: the core schema (common 0001: gc and the append-only trigger), Kanban (0012: tasks) and the
/// ryusei namespace (0001 tables, 0003 and 0004 seal migrations, 0006 member agents). It avoids the vault migration, which needs the pgvector extension.
/// </summary>
public sealed class RyuseiSealDb : PgFixture, IAsyncLifetime
{
    public override async ValueTask InitializeAsync()
    {
        if (PgSource.IsUnsupportedHost)
            return;
        await base.InitializeAsync();
        var assembly = typeof(Bazaar.Server.Sql.SqlAssembly).Assembly;
        var common = new EmbeddedMigrationSource(assembly).Load(MigrationRunner.Common);
        await new MigrationRunner(DataSource).MigrateAsync(new InMemoryMigrationSource(common.Where(f => f.Version is 1 or 12)), MigrationRunner.Common);
        foreach (var file in new EmbeddedMigrationSource(assembly).Load("ryusei").Where(f => f.Version is 1 or 3 or 4 or 6).OrderBy(f => f.Version))
        {
            await using var cmd = DataSource.CreateCommand(file.Sql);
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
