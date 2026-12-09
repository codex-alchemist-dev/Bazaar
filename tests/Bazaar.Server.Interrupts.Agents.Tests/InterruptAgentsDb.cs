using Bazaar.Server.Data.Migrations;
using Bazaar.Testing.Postgres;
using Cdax.Database;

namespace Bazaar.Server.Interrupts.Agents.Tests;

/// <summary>A per-class database with the interrupt frame migrations (common 0015, interrupts namespace) applied.</summary>
public sealed class InterruptAgentsDb : PgFixture, IAsyncLifetime
{
    public override async ValueTask InitializeAsync()
    {
        if (PgSource.IsUnsupportedHost)
            return;
        await base.InitializeAsync();
        var embedded = new EmbeddedMigrationSource(typeof(Bazaar.Server.Sql.SqlAssembly).Assembly);
        var files = embedded.Load(MigrationRunner.Common).Where(f => f.Version == 15).Concat(embedded.Load("interrupts"));
        await new MigrationRunner(DataSource).MigrateAsync(new InMemoryMigrationSource(files), MigrationRunner.Common);
    }
}
