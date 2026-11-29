using Bazaar.Server.Settings;
using Bazaar.Server.Wire.Discovery;
using Bazaar.Wire.Abstractions;
using Bazaar.Wire.Schema;
using Cdax.Settings;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Host.Composition;

/// <summary>
/// Host side of the wire discovery component (doc 90 sections 6 and 8): the schema source and the bridge from the settings store to
/// the module. Each transport and codec module registers its own <see cref="IWireDiscoveryContribution"/>; the host only composes them.
/// The module itself is <see cref="WireDiscoveryComponent"/>, listed in <see cref="HostComponents"/>.
/// </summary>
public static class WireDiscoveryHostComposition
{
    /// <summary>Registers the host pieces the discovery module needs. Safe when the component is disabled: nothing reads these.</summary>
    public static IServiceCollection AddBazaarHostWireDiscovery(this IServiceCollection services)
    {
        services.TryAddSingleton<IWireSchemaSource, EmbeddedWireSchemaSource>();
        services.TryAddSingleton<IWireDiscoverySettingsReader, SettingStoreWireDiscoveryReader>();
        return services;
    }
}

/// <summary>Reads the discovery keys from <see cref="ISettingStore"/>.</summary>
internal sealed class SettingStoreWireDiscoveryReader(ISettingStore store) : IWireDiscoverySettingsReader
{
    public async Task<WireDiscoverySettingValues> ReadAsync(CancellationToken cancellationToken) => new(
        await store.GetAsync(WireDiscoverySettings.Enabled, cancellationToken: cancellationToken).ConfigureAwait(false),
        await store.GetAsync(WireDiscoverySettings.PermitLimit, cancellationToken: cancellationToken).ConfigureAwait(false),
        await store.GetAsync(WireDiscoverySettings.WindowSeconds, cancellationToken: cancellationToken).ConfigureAwait(false));
}
