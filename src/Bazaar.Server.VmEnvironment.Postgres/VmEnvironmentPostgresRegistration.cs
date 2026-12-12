using Bazaar.Server.VmEnvironment.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.VmEnvironment.Postgres;

/// <summary>Registers the Postgres wait list of the vm-environment module.</summary>
public static class VmEnvironmentPostgresRegistration
{
    /// <summary>
    /// Registers <see cref="PostgresEnvironmentWaitlistStore"/> as <see cref="IEnvironmentWaitlistStore"/> with Replace, so it wins whether it
    /// runs before or after the module's in-memory default (which is a TryAdd). The host must register an Npgsql data source.
    /// </summary>
    public static IServiceCollection AddBazaarVmEnvironmentPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IEnvironmentWaitlistStore, PostgresEnvironmentWaitlistStore>());
        return services;
    }
}
