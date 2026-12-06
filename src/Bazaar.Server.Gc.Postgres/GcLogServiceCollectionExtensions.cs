using Bazaar.Server.Agents.Turns.Posting;
using Bazaar.Server.Constellation.Tiles;
using Bazaar.Server.Gc.Consumers;
using Bazaar.Server.Gc.Create;
using Bazaar.Server.Gc.Members;
using Bazaar.Server.Gc.Provenance;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Gc.Wire;
using Bazaar.Server.Gc.Write;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Bazaar.Server.Gc.Postgres;

public static class GcLogServiceCollectionExtensions
{
    /// <summary>
    /// Registers everything the <c>gc</c> component needs from Postgres, in the order the component ran it before the split: the log
    /// (<see cref="AddGcLog"/>), the viewer rules, the wire glue, the agent post sink, and the provisioner and ensurer other modules
    /// use to create and find their rooms (doc 40 section 5a). The host calls this next to <c>GcComponent</c>. Needs an
    /// <c>NpgsqlDataSource</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarGcPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddGcLog();
        services.AddGcReadAccess();
        services.AddBazaarGcWire();
        services.AddGcAgentPostSink();
        // The GC's part of the Constellation graph (doc 19): gc nodes and parent edges, members and owner only.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IConstellationGraphContributor, GcGraphContributor>());
        // Screenshot nodes and mentions edges from entry_ref (doc 19, Screenshot and mention relations, PROPOSED).
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IConstellationGraphContributor, GcReferenceGraphContributor>());
        services.TryAddSingleton<GcCatchUpReader>();
        services.TryAddSingleton<IGcCatchUpProvider>(sp => sp.GetRequiredService<GcCatchUpReader>());
        services.TryAddSingleton<GcCreateService>();
        services.TryAddSingleton<IGcProvisioner>(sp => sp.GetRequiredService<GcCreateService>());
        services.TryAddSingleton<IGcEnsurer>(sp => sp.GetRequiredService<GcCreateService>());
        return services;
    }

    /// <summary>
    /// Registers the GC log writer, reader, post-commit notifier, process-wide listener and tail follower. The host must also
    /// register an <c>NpgsqlDataSource</c> and an <see cref="IGcReadAccess"/> (there is no default: viewer rules are not optional).
    /// </summary>
    public static IServiceCollection AddGcLog(this IServiceCollection services)
    {
        services.AddSingleton<CoalescingGcNotifier>();
        services.AddSingleton<IGcNotifier>(sp => sp.GetRequiredService<CoalescingGcNotifier>());
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<CoalescingGcNotifier>());
        services.AddBazaarGcProvenance();
        services.AddSingleton<IGcLogWriter, GcLogWriter>();
        // The provisioner other modules use to create GCs and add members (doc 40 section 5a); the Ryusei component registers the same service.
        services.TryAddSingleton(sp => new GcCreateService(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IGcProvisioner>(sp => sp.GetRequiredService<GcCreateService>());
        services.AddSingleton<IGcLogReader, GcLogReader>();
        services.AddSingleton<GcNotifyListener>();
        services.TryAddSingleton<IGcWakeSource>(sp => sp.GetRequiredService<GcNotifyListener>());
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<GcNotifyListener>());
        services.AddSingleton<GcTail>();
        // TODO(component): the consumers are a separate component; move this call to the host composition once it has its own wiring.
        services.AddBazaarGcConsumers();
        return services;
    }

    /// <summary>
    /// Registers the Postgres-backed viewer rules (<see cref="GcReadAccess"/>) as the <see cref="IGcReadAccess"/> the reader
    /// asks before every read. Call it with <see cref="AddGcLog"/>; the reader resolves nothing without it.
    /// </summary>
    public static IServiceCollection AddGcReadAccess(this IServiceCollection services)
    {
        services.AddSingleton<IGcReadAccess, GcReadAccess>();
        // The one access-request store; the DM access flow in the GC metadata module writes it and the read rule above reads its approved rows.
        services.TryAddSingleton<IGcAccessRequestStore>(sp => new GcAccessRequestStore(sp.GetRequiredService<NpgsqlDataSource>()));
        // Fail closed: without the GC metadata module (which replaces this) an owner read of a DM is refused, never granted unaudited.
        services.TryAddSingleton<IGcOwnerReadAudit, UnavailableOwnerReadAudit>();
        return services;
    }
}
