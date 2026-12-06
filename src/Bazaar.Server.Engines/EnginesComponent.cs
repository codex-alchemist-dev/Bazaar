using Bazaar.Contracts.Engines;
using Bazaar.Server.Engines.Registry;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Engines;

/// <summary>
/// The Engines module as a Bazaar Component (docs/design/20). It registers the <see cref="EngineCapabilityRegistry"/>, filled from every
/// <see cref="EngineManifest"/> the engine components register (the Luau and Godot components, for example). The Postgres grant store and the
/// <c>IEngineGrantReader</c> the dispatcher reads come from <c>AddBazaarEnginesPostgres</c> in <c>Bazaar.Server.Engines.Postgres</c>,
/// which the host calls. Without it the relay keeps its deny-all default. Its SQL is the <c>engines</c> migration namespace, embedded
/// in the Postgres assembly under <c>Data/Sql/engines</c>.
/// </summary>
public sealed class EnginesComponent : ICdaxModule
{
    /// <summary>Migration namespace and history key for this component's SQL.</summary>
    public const string MigrationProvider = "engines";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "engines",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:engines"],
        Description: "Engine integration module that holds the grants allowing agents to call Godot and Roblox engines; the relay denies all calls without it.",
        Tags: ["integration", "security"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(sp => BuildRegistry(sp.GetServices<EngineManifest>()));
        services.AddModuleHealth(Manifest);
    }

    /// <summary>Registers every manifest once. A duplicate engine id fails here, at the first resolve, not silently.</summary>
    private static EngineCapabilityRegistry BuildRegistry(IEnumerable<EngineManifest> manifests)
    {
        var registry = new EngineCapabilityRegistry();
        foreach (EngineManifest manifest in manifests)
        {
            registry.Register(manifest);
        }

        return registry;
    }
}
