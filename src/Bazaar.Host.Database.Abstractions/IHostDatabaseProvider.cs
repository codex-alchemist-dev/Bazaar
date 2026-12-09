using System.Data.Common;
using Cdax.Core;
using Cdax.Database;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Host.Database;

/// <summary>
/// The pre-module data source port (docs/design/BAZAAR-COMPONENTS.md section 3.4, PROPOSED). Host start-up steps and operator
/// subcommands run before any module loads, so they cannot take <c>IDatabase</c> from DI. The database provider component
/// implements this port; the host finds it through the distribution list and never names a provider package.
/// </summary>
public interface IHostDatabaseProvider
{
    /// <summary>
    /// Registers the shared <see cref="DbDataSource"/> under the provider's own data source type, for the provider's store projects
    /// (doc 04 rule 1: only provider and store projects name the provider package). Registrations use <c>TryAdd</c>, so calling it twice is harmless.
    /// </summary>
    void RegisterDataSourceServices(IServiceCollection services);

    /// <summary>Builds the pooled data source for a connection string without connecting. The string never reaches logs.</summary>
    DbDataSource CreateDataSource(string connectionString);

    /// <summary>
    /// Creates Bazaar's migration runner over a data source. <paramref name="components"/> orders the component namespaces;
    /// <paramref name="isEnabled"/> (null: all on) leaves the files of a switched-off component unapplied.
    /// </summary>
    IMigrationRunner CreateMigrationRunner(
        DbDataSource dataSource,
        IEnumerable<ComponentManifest>? components = null,
        Func<ComponentManifest, bool>? isEnabled = null);

    /// <summary>Creates the one-instance guard (doc 03 startup step 3) over the shared data source.</summary>
    IInstanceLock CreateInstanceLock(IHostDataSource dataSource);
}

/// <summary>The host's one shared data source, resolved once from the bootstrap secret reference.</summary>
public interface IHostDataSource
{
    /// <summary>Returns the shared data source, creating it on first use.</summary>
    ValueTask<DbDataSource> GetAsync(CancellationToken ct);
}
