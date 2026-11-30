using Bazaar.Server.Company.Constitution;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Constitution.Postgres;

/// <summary>Registers the Postgres acknowledgement store for the Constitution module.</summary>
public static class ConstitutionPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PgConstitutionAckStore"/> as <see cref="IConstitutionAckStore"/> (TryAdd). The module's acknowledgement
    /// service needs it, so the host calls this next to the component. Needs an <c>NpgsqlDataSource</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarConstitutionPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IConstitutionAckStore>(sp => new PgConstitutionAckStore(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}
