using Bazaar.Server.Data.Migrations;
using Bazaar.Testing.Postgres;
using Cdax.Database;

namespace Bazaar.Server.Alerts.Tests;

/// <summary>A per-class database with the <c>alerts</c> migration namespace applied (no cluster roles needed: the grants are conditional).</summary>
public sealed class AlertDb : PgFixture, IAsyncLifetime
{
    public override async ValueTask InitializeAsync()
    {
        if (PgSource.IsUnsupportedHost)
        {
            return;
        }

        await base.InitializeAsync();
        var embedded = new EmbeddedMigrationSource(typeof(Bazaar.Server.Sql.SqlAssembly).Assembly);
        await new MigrationRunner(DataSource).MigrateAsync(new InMemoryMigrationSource(embedded.Load("alerts")), "alerts");
    }
}
