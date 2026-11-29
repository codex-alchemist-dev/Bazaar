using Bazaar.Server.Agents.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Mentions.Postgres;

/// <summary>Registers the Postgres principal handle store.</summary>
public static class MentionsPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PrincipalHandleRepository"/> and exposes it as <see cref="IAgentHandleAssigner"/> (TryAdd). The
    /// repository needs an <c>NpgsqlDataSource</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarMentionsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(sp => new PrincipalHandleRepository(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IAgentHandleAssigner>(sp => sp.GetRequiredService<PrincipalHandleRepository>());
        return services;
    }
}
