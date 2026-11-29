using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Wire.Sync;
using Bazaar.Server.Agents.Turns.Posting;
using Bazaar.Server.Gc.Create;
using Bazaar.Server.Gc.Wire;
using Bazaar.Server.Gc.Write;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Gc;

/// <summary>
/// The GC log as a Bazaar Component (docs/design/BAZAAR-COMPONENTS.md, docs/design/01-gc-data-model.md). It registers the log writer
/// and reader, the viewer rules, and the wire glue (stream source, access policy, notification source, the subscribe, send and
/// history handlers, and the dispatcher). It needs the kernel's <c>NpgsqlDataSource</c> and the wire and sync services, and depends
/// on no other component. The order of the registrations is the order the host ran them before the conversion.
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
        Provides: ["feature:gc-log", "feature:gc-wire"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        // Same order as before: the log first (AddBazaarGcWire skips it when it is already present), then the viewer rules.
        services.AddGcLog();
        services.AddGcReadAccess();
        services.AddBazaarGcWire();

        // Agent posts go to the GC log (doc 06 "Turn loop" step 5). Registered here, not only in the host, so the sink is live
        // with the GC component. TryAdd keeps any sink the host already set.
        services.AddGcAgentPostSink();

        // The seam other modules use to create and find their rooms (doc 40 section 5a, step 5). Without it the ward, vent, mail
        // and fork writers have no way to make a GC.
        services.TryAddSingleton<GcCreateService>();
        services.TryAddSingleton<IGcProvisioner>(sp => sp.GetRequiredService<GcCreateService>());
        services.TryAddSingleton<IGcEnsurer>(sp => sp.GetRequiredService<GcCreateService>());

        // The GC backread for turn context (doc 06 "Context assembly"). It runs after the soul charter, by ContextSourceOrder.
        services.TryAddSingleton(new GcContextOptions());
        services.AddSingleton<IContextSource>(sp => new GcContextSource(
            sp.GetRequiredService<IGcStreamSource>(),
            sp.GetRequiredService<IGcReadAccess>(),
            sp.GetRequiredService<GcContextOptions>()));

        // The Gc settings keys, contributed to the registry the host composes.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, GcSettingContribution>());
    }
}
