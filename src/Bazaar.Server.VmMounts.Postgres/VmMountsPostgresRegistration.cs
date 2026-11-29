using Bazaar.Server.VmMounts.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.VmMounts.Postgres;

/// <summary>Registers the Postgres stores of the scoped-mount module.</summary>
public static class VmMountsPostgresRegistration
{
    /// <summary>
    /// Registers <see cref="PostgresScopedMountStore"/> as <see cref="IScopedMountStore"/> and <see cref="PostgresCanaryStore"/> as
    /// <see cref="ICanaryStore"/> (TryAdd). The host must register an Npgsql data source first. Without this call the mount manager
    /// cannot be resolved, which is the safe failure.
    /// </summary>
    public static IServiceCollection AddBazaarVmMountsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IScopedMountStore, PostgresScopedMountStore>();
        services.TryAddSingleton<ICanaryStore, PostgresCanaryStore>();
        return services;
    }
}
