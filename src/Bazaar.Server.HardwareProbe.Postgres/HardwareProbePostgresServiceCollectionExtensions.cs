using Bazaar.Degradation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.HardwareProbe.Postgres;

/// <summary>Registers the durable hardware profile store.</summary>
public static class HardwareProbePostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PostgresHardwareProfileStore"/> as <see cref="IHardwareProfileStore"/>, replacing an earlier registration of
    /// the refusing default (the hardware probe component only adds it when none is registered; with no data source it stays and health names the missing database). Needs an
    /// <c>NpgsqlDataSource</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarHardwareProbePostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IHardwareProfileStore>(sp =>
            sp.GetService<NpgsqlDataSource>() is not null
                ? ActivatorUtilities.CreateInstance<PostgresHardwareProfileStore>(sp)
                : new UnavailableHardwareProfileStore(DatabaseDegradation.Report(sp, "hardware-probe", "profile-store", "Hardware Probe Postgres"))));
        return services;
    }
}
