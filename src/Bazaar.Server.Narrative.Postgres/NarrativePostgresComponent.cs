using Bazaar.Degradation;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Narrative.Postgres;

/// <summary>
/// The Postgres provider of the narrative track (docs/design/76-reimport-and-export-framework.md section 8.4): the append-only
/// <c>narrative_event</c> store, whose SQL ships with <c>Bazaar.Server.Narrative</c>. The registration is
/// <see cref="NarrativePostgresServiceCollectionExtensions.AddBazaarNarrativePostgres"/>, which the host calls next to the other Postgres providers.
/// </summary>
public sealed class NarrativePostgresComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "narrative-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["narrative"],
        Provides: ["feature:narrative-postgres"],
        Description: "Postgres provider for the narrative track: the append-only narrative_event store.",
        Tags: ["narrative", "postgres", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
    }
}

/// <summary>Registers the durable narrative store. Call it before the narrative component's own registrations, so it wins over the refusing default.</summary>
public static class NarrativePostgresServiceCollectionExtensions
{
    /// <summary>Registers <see cref="PostgresNarrativeStore"/> as <see cref="INarrativeStore"/> (TryAdd). Needs the host's <see cref="NpgsqlDataSource"/>; it resolves on first use.</summary>
    public static IServiceCollection AddBazaarNarrativePostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<INarrativeStore>(sp =>
            sp.GetService<NpgsqlDataSource>() is { } dataSource
                ? new PostgresNarrativeStore(dataSource)
                : new UnavailableNarrativeStore(DatabaseDegradation.Report(sp, "narrative", "event-store", "Narrative Postgres"))));
        return services;
    }
}
