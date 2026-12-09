using System.Data.Common;
using Bazaar.Server.Data.Migrations;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Database;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Host.Database.Postgres;

/// <summary>
/// The Postgres database provider for the host (docs/design/BAZAAR-COMPONENTS.md section 3.4, PROPOSED). It owns the one reference to
/// <c>Npgsql</c> that host start-up needs: it builds the data source, creates the instance lock and exposes the shared source to the
/// <c>*.Postgres</c> store projects as <see cref="NpgsqlDataSource"/> (doc 04 rule 1).
/// </summary>
public sealed class PostgresDatabaseComponent : ICdaxModule, IHostDatabaseProvider
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "database-postgres-host",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["database:host-provider:postgres"],
        Description: "Postgres provider for host start-up: builds the shared data source and the one-instance advisory lock.",
        Tags: ["data", "provider", "postgres"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton<IHostDatabaseProvider>(this);
        RegisterDataSourceServices(services);
    }

    /// <inheritdoc />
    public void RegisterDataSourceServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        // The store projects take the Npgsql type; it is the same instance the host shares as DbDataSource.
        services.TryAddSingleton(sp => (NpgsqlDataSource)sp.GetRequiredService<DbDataSource>());
    }

    /// <inheritdoc />
    public DbDataSource CreateDataSource(string connectionString) => NpgsqlDataSource.Create(connectionString);

    /// <inheritdoc />
    public IMigrationRunner CreateMigrationRunner(
        DbDataSource dataSource,
        IEnumerable<ComponentManifest>? components = null,
        Func<ComponentManifest, bool>? isEnabled = null) =>
        new MigrationRunner((NpgsqlDataSource)dataSource, components: components, isEnabled: isEnabled);

    /// <inheritdoc />
    public IInstanceLock CreateInstanceLock(IHostDataSource dataSource) => new PostgresInstanceLock(dataSource);
}
