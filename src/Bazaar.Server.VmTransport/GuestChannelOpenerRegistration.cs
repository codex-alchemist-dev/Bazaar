using Bazaar.Degradation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.VmTransport;

/// <summary>Registration of the guest channel opener (doc 16 "Channel opener", PROPOSED).</summary>
public static class GuestChannelOpenerRegistration
{
    /// <summary>
    /// Registers <see cref="GuestChannelOpener"/> as a hosted service that is built only when everything it needs is registered when the host
    /// starts: an <see cref="IGuestOpenTargets"/>, a listener, and the channel factory, registry and registrar that
    /// <see cref="VmTransportRegistration.AddBazaarVmTransport"/> adds. The check runs at resolve time, not at registration, so the result does
    /// not depend on which component registered first. When any is missing the service is an idle no-op (fail closed), so a host that cannot say
    /// which VMs run and with what nonce behaves as it did before. An <see cref="IGuestPeerIdResolver"/> is used when registered. The options are
    /// TryAdd, so a host can set its own first. Calling it twice registers one opener.
    /// </summary>
    public static IServiceCollection AddBazaarVmGuestOpener(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (services.Any(d => d.ServiceType == typeof(OpenerRegistered)))
        {
            return services;
        }

        services.AddSingleton(new OpenerRegistered());
        services.TryAddSingleton(new GuestChannelOpenerOptions());
        services.AddHostedServiceOrIdle(
            "vm-transport",
            "channel-opener",
            [typeof(IGuestOpenTargets), typeof(IGuestConnectionListener), typeof(GuestChannelFactory), typeof(GuestChannelRegistry), typeof(GuestChannelRegistrar)],
            sp => ActivatorUtilities.CreateInstance<GuestChannelOpener>(sp));
        return services;
    }

    /// <summary>Marks that the opener is registered, so a second call adds nothing.</summary>
    private sealed record OpenerRegistered;
}
