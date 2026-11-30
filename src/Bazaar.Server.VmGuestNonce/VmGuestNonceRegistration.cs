using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.VmTransport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.VmGuestNonce;

/// <summary>Registration of the guest nonce ledger and the guest link provisioner (doc 16 "Guest nonce", PROPOSED).</summary>
public static class VmGuestNonceRegistration
{
    /// <summary>
    /// Registers the ledger (as both <see cref="IGuestNonceLedger"/> and <see cref="IGuestNonceVerifier"/>, the same instance), the options and the clock, and the <see cref="GuestLinkProvisioner"/> as an <see cref="IVmStartedObserver"/>. It registers no store: the host must register an
    /// <see cref="IGuestNonceStore"/> (the Postgres one in production), so resolving the ledger without one fails instead of keeping nonces in memory.
    /// </summary>
    public static IServiceCollection AddBazaarVmGuestNonce(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(new GuestNonceOptions());
        services.TryAddSingleton<GuestNonceLedger>();
        services.TryAddSingleton<IGuestNonceLedger>(sp => sp.GetRequiredService<GuestNonceLedger>());
        services.TryAddSingleton<IGuestNonceVerifier>(sp => sp.GetRequiredService<IGuestNonceLedger>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IVmStartedObserver, GuestLinkProvisioner>());
        return services;
    }
}
