using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.HardwareProbe.Postgres;

/// <summary>Registers the durable hardware profile store.</summary>
public static class HardwareProbePostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PostgresHardwareProfileStore"/> as <see cref="IHardwareProfileStore"/>, replacing an earlier registration of
    /// the process-local default (the hardware probe component only adds that default when none is registered). Needs an
    /// <c>NpgsqlDataSource</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarHardwareProbePostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IHardwareProfileStore, PostgresHardwareProfileStore>());
        return services;
    }
}
