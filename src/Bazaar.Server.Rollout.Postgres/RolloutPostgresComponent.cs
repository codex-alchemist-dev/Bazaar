using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Rollout.Postgres;

/// <summary>The Postgres provider for release records (doc 49 section 6). It registers the store seam; nothing else.</summary>
public sealed class RolloutPostgresComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "rollout-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["rollout:provider:postgres"],
        Description: "Postgres provider for staged-ring rollout release records.",
        Tags: ["operations", "provider", "data"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest, ModuleProbe.Resolves<NpgsqlDataSource>("data-source"), ModuleProbe.Resolves<IRolloutStore>("rollout-store"));
        services.TryAddSingleton<IRolloutStore>(sp => new PgRolloutStore(sp.GetRequiredService<NpgsqlDataSource>()));
    }
}
