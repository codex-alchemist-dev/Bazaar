using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Gc.Mentions;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Wire.Sync;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Gc;

/// <summary>
/// The GC log as a Bazaar Component (docs/design/BAZAAR-COMPONENTS.md, docs/design/01-gc-data-model.md). It registers the turn-context
/// backread and the Gc settings keys. The log writer and reader, the viewer rules, the wire glue (stream source, access policy,
/// notification source, the subscribe, send and history handlers, and the dispatcher), the provisioner and the agent post sink need
/// Postgres, so the <c>Bazaar.Server.Gc.Postgres</c> project registers them (<c>AddBazaarGcPostgres</c>) and the host calls that next to
/// this component. The component depends on no other component.
/// </summary>
/// <remarks>
/// TODO(component): the GC tables still live in the shared <c>common/</c> migration folder
/// (<c>src/Bazaar.Server.Sql/Data/Sql/common/</c>). Move them to namespace "gc" once agent/wp-migration-namespaces merges.
/// Until then this component owns no migration files.
/// </remarks>
public sealed class GcComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "gc",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["agent-turns"],
        Provides: ["feature:gc-log", "feature:gc-wire"],
        Description: "The GC log: the append-only company message log, its turn-context backread, and the Gc settings keys.",
        Tags: ["chat", "data"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, GcEndpoints>();
        services.AddModuleHealth(Manifest,
            ModuleProbe.Resolves<IContextSource>("context-source"),
            ModuleProbe.Resolves<GcContextOptions>("context-options"));
        // The GC backread for turn context (doc 06 "Context assembly"). It runs after the soul charter, by ContextSourceOrder.
        services.TryAddSingleton(new GcContextOptions());
        services.AddSingleton<IContextSource>(sp => new GcContextSource(
            sp.GetRequiredService<IGcAgentContextReader>(),
            sp.GetRequiredService<IGcReadAccess>(),
            sp.GetService<GcContextOptions>() ?? new GcContextOptions()));

        // The Gc settings keys, contributed to the registry the host composes.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, GcSettingContribution>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Bazaar.Server.Blobs.IBlobSizeLimit, GcBlobSizeLimit>());
        services.TryAddSingleton<IGcMessageLimit, GcMessageLimit>();
        services.TryAddSingleton<IBroadcastLimitSource, GcBroadcastLimitSource>();
        services.TryAddSingleton(sp => new BroadcastMentionService(sp.GetService<IBroadcastLimitSource>(), sp.GetService<IBroadcastRateCounter>()));
    }
}
