using Bazaar.Server.Vms.Environments;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Vms.Postgres;

/// <summary>The Postgres provider of the Vms module: the environment repository over <c>environment_vm</c> and its siblings.</summary>
public static class VmsPostgresRegistration
{
    /// <summary>
    /// Registers <see cref="EnvironmentRepository"/> as <see cref="IEnvironmentRepository"/> (TryAdd). Needs the shared
    /// <see cref="NpgsqlDataSource"/> in the container. Call it before <c>AddBazaarVms</c>, which builds the stores over the repository.
    /// </summary>
    public static IServiceCollection AddBazaarVmsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IEnvironmentRepository>(sp => new EnvironmentRepository(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}
