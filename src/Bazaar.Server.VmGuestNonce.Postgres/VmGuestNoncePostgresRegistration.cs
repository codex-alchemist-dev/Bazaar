using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.VmGuestNonce.Postgres;

/// <summary>Registers the Postgres store of the guest nonce ledger.</summary>
public static class VmGuestNoncePostgresRegistration
{
    /// <summary>
    /// Registers <see cref="PostgresGuestNonceStore"/> as <see cref="IGuestNonceStore"/>. The host must register an Npgsql data source first.
    /// </summary>
    /// <remarks>
    /// Order independence: the core module registers its in-memory store with TryAdd (its default). This call uses Replace, which removes the
    /// first existing registration and appends ours as the last one; the last registration wins at resolution. So the Postgres store wins
    /// when this runs before the default (the default's TryAdd is then a no-op) and when it runs after it. The one requirement is that the
    /// core module's default stays a TryAdd registration: a plain AddSingleton in the core that runs after this call would win instead.
    /// </remarks>
    public static IServiceCollection AddBazaarVmGuestNoncePostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IGuestNonceStore, PostgresGuestNonceStore>());
        return services;
    }
}
