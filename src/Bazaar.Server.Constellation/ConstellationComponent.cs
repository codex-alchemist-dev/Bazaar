using Bazaar.Degradation;
using Bazaar.Server.Constellation.Layout;
using Bazaar.Server.Constellation.Tiles;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Settings;
using Bazaar.Server.Vault.Index;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Constellation;

/// <summary>
/// Constellation as a Bazaar Component (docs/design/19-constellation-and-git-solar-system.md, docs/design/BAZAAR-COMPONENTS.md).
/// It registers the tile handler, the on-demand layout tile source and the default (empty) graph source. The layout and clustering code is pure library code and needs no
/// registration. It depends on no other component.
/// </summary>
/// <remarks>
/// Migration 0020 (<c>constellation_views</c>) stays in <c>Data/Sql/common/</c> by decision (coordinator, 2026-11-01). Moving an
/// applied migration changes its identity, so the component's migration namespace is not used yet. A later wave moves it.
/// </remarks>
public sealed partial class ConstellationComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "constellation",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:constellation", "feature:constellation:tiles", "feature:memory"],
        // The Vault graph is used only when Constellation:VaultId is set (doc 40, section 3). The git service backs agent memory.
        SoftDependsOn: ["vault", "git"],
        Description: "Builds the Constellation graph view of company knowledge, with layout and tile rendering, and reads the Vault graph when one is configured.",
        Tags: ["constellation", "memory"]);

    public ComponentManifest Manifest => ManifestDefinition;

    /// <summary>Configuration key for the Vault whose documents form the graph. Without it the graph stays empty.</summary>
    public const string VaultIdKey = "Constellation:VaultId";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        // The base graph is the Vault when one is configured, else empty. Source features (gc, task, pr, commit, branch, screenshot)
        // add their nodes and edges through IConstellationGraphContributor; the composite merges them (doc 19, Data and interfaces).
        var vaultConfigured = Guid.TryParse(configuration[VaultIdKey], out var vaultId);
        services.TryAddSingleton<IConstellationGraphSource>(sp =>
        {
            // The index comes from the Vault component (IVaultGraphIndex); core does not construct the Postgres repository.
            // Without the Vault the graph stays empty (section 4.3).
            IConstellationGraphSource baseSource = vaultConfigured && sp.GetOptional<IVaultGraphIndex>("constellation", "vault-graph") is { } index
                ? new VaultGraphSource(index, vaultId)
                : new ConstellationEmptyGraphSource();
            return new CompositeGraphSource(baseSource, sp.GetServices<IConstellationGraphContributor>());
        });
        // The deterministic orbit layout, for consumers that depend on the contract only (the Git Solar System, doc 19).
        services.TryAddSingleton<IConstellationOrbitLayout, SolarOrbitLayoutService>();
        services.TryAddSingleton<IConstellationTileSource, LayoutTileSource>();
        services.TryAddSingleton<IGraphViewerFactory, VaultGraphViewerFactory>();

        // Agent memory is part of this module (doc 19, Agent memory governance). It stays inert until Memory:Vault:RepoPath is set.
        AddMemoryServices(services, configuration);

        // The memory graph store and its write-path sink live in Bazaar.Server.Constellation (the memory graph, docs/design/
        // constellation-memory-graph.md). That project references this one, so the host registers them after the components.

        // TODO(settings): read the stored constellation.node_cap per request. Until the settings reader is wired here, the handler
        // uses the shipped default, which is the same bound the settings store enforces.
        services.TryAddSingleton(sp => new ConstellationTileHandler(
            sp.GetRequiredService<IConstellationTileSource>(),
            ConstellationSettings.NodeCap.Default));
        services.TryAddSingleton<IConstellationTileHandler>(sp => sp.GetRequiredService<ConstellationTileHandler>());
        services.TryAddSingleton<IConstellationGraphReadHandler>(sp => new ConstellationGraphReadHandler(
            sp.GetRequiredService<IConstellationGraphSource>(),
            ConstellationSettings.NodeCap.Default));
    }
}
