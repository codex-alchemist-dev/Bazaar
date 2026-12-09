using Bazaar.Server.VmEgress;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.VmEgress.Postgres;

/// <summary>Registers the Postgres allowlist store of the VM egress module.</summary>
public static class VmEgressPostgresRegistration
{
    /// <summary>
    /// Registers <see cref="PostgresEgressAllowlistStore"/> as <see cref="IEgressAllowlistStore"/> with <c>Replace</c>, so it takes the slot from
    /// the module's <c>UnavailableEgressAllowlistStore</c> default in either call order. The host must register an Npgsql data source first.
    /// </summary>
    public static IServiceCollection AddBazaarVmEgressPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IEgressAllowlistStore>(
            sp => new PostgresEgressAllowlistStore(sp.GetRequiredService<Npgsql.NpgsqlDataSource>())));
        return services;
    }
}
