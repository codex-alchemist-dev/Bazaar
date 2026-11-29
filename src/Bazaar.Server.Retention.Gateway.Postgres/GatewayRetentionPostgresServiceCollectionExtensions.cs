using Bazaar.Server.Retention;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Retention.Gateway.Postgres;

/// <summary>Registers the Postgres retention store for <c>gw_usage</c>.</summary>
public static class GatewayRetentionPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="GatewayUsageRetentionStore"/> with the retention sweeper (TryAddEnumerable, so a second call adds nothing).
    /// The host calls this next to <c>GatewayRetentionComponent</c>. Needs an <c>NpgsqlDataSource</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarGatewayRetentionPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRetentionStore, GatewayUsageRetentionStore>());
        return services;
    }
}
