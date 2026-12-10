using Bazaar.Host.Database;
using Bazaar.Server.Data.Migrations;
using Bazaar.Server.Host.Composition;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Database;

namespace Bazaar.Server.Host.Startup;

/// <summary>Startup step 4: the database schema must match this build exactly. Migrations never run at start; only <c>migrate</c> applies them.</summary>
public sealed class MigrationSchemaGate(HostDatabaseConnection database, IHostDatabaseProvider provider, IConfiguration? configuration = null) : ISchemaGate
{
    public async Task EnsureCurrentAsync(CancellationToken ct)
    {
        var dataSource = await database.GetAsync(ct);
        var source = HostMigrations.Source();
        var components = HostComponents.All.Select(c => c.Manifest);
        await provider.CreateMigrationRunner(dataSource, components: components, isEnabled: configuration is null ? null : manifest => CdaxModuleRegistration.IsEnabled(configuration, manifest)).EnsureCurrentAsync(source, MigrateCommand.CurrentProvider(), ct);
    }
}
