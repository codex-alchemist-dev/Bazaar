using Bazaar.Degradation;
using Bazaar.Server.EngineDispatch;
using Bazaar.Server.Wire.Connection;
using Bazaar.Server.Wire.Sync;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.EngineRelay;

/// <summary>Registration of the relay wire adapters (doc 02, doc 20).</summary>
public static class EngineRelayServiceCollectionExtensions
{
    /// <summary>
    /// Registers the target directory, the publisher and the <c>engine.relay.result</c> and <c>engine.grant.verify</c> handlers. The host supplies
    /// <see cref="IWireConnectionDirectory"/> (the wire kernel), <see cref="EngineRelayBroker"/> and, optionally, <see cref="SyncOptions"/>.
    /// The publisher reaches the broker lazily to tell it when a device's connection ends; the broker needs the publisher, so
    /// resolving it at construction would loop.
    /// </summary>
    public static IServiceCollection AddBazaarEngineRelay(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        // Both need the wire kernel's connection directory. Without the wire module there is no device to relay to: the directory finds
        // no target (the call fails at once, nothing is queued) and the publisher refuses. The two handlers below are only ever
        // resolved by the wire kernel, so without it they sit idle.
        Type[] wireNeeds = [typeof(IWireConnectionDirectory)];
        services.TryAddSingletonOrUnavailable<IRelayTargetDirectory>(
            "engine-relay",
            "target-directory",
            wireNeeds,
            sp => new WireRelayTargetDirectory(sp.GetRequiredService<IWireConnectionDirectory>()),
            _ => new NoRelayTargetDirectory());
        services.TryAddSingletonOrUnavailable<IRelayPublisher>(
            "engine-relay",
            "publisher",
            wireNeeds,
            sp => new WireRelayPublisher(
                sp.GetRequiredService<IWireConnectionDirectory>(),
                deviceId => sp.GetRequiredService<EngineRelayBroker>().DeviceClosed(deviceId),
                sp.GetService<SyncOptions>(),
                sp.GetService<TimeProvider>()),
            part => new UnavailableRelayPublisher(part));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWireRequestHandler, EngineRelayResultHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWireRequestHandler, EngineGrantVerifyHandler>());
        return services;
    }
}
