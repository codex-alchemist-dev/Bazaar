using Bazaar.Server.Data.Migrations;
using Bazaar.Server.Souls.Retirement;
using Bazaar.Testing.Postgres;
using Cdax.Database;

namespace Bazaar.Server.Tests.Souls.Retirement;

public sealed class RetirementDb : PgFixture, IAsyncLifetime
{
    public override async ValueTask InitializeAsync()
    {
        if (PgSource.IsUnsupportedHost)
            return;
        await base.InitializeAsync();
        // souls/0003 alters soul_versions, which common/0014 creates (it has no foreign keys, so it stands alone).
        var common = new EmbeddedMigrationSource(typeof(Bazaar.Server.Sql.SqlAssembly).Assembly).Load(MigrationRunner.Common);
        await new MigrationRunner(DataSource).MigrateAsync(new InMemoryMigrationSource(common.Where(f => f.Version == 14)), MigrationRunner.Common);
        var soulFiles = new EmbeddedMigrationSource(typeof(Bazaar.Server.Souls.Postgres.PostgresSoulBindings).Assembly).Load("souls");
        foreach (var file in soulFiles.OrderBy(f => f.Version))
        {
            await using var apply = DataSource.CreateCommand(file.Sql);
            await apply.ExecuteNonQueryAsync();
        }
    }
}
