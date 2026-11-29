using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.MemberRoster.Postgres;

public static class MemberRosterPostgresRegistration
{
    /// <summary>
    /// Registers <see cref="PostgresMemberRowSource"/> as <see cref="IMemberRowSource"/> (TryAdd). Needs the shared <see cref="NpgsqlDataSource"/> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarMemberRosterPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IMemberRowSource>(sp => new PostgresMemberRowSource(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}
