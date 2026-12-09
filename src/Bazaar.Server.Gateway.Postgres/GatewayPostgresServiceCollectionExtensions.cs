using Bazaar.Server.Gateway.Data;
using Bazaar.Server.Gateway.Policy;
using Bazaar.Server.Gateway.Usage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Gateway.Postgres;

/// <summary>Registers the Postgres stores of the model gateway (docs 04, 05): usage, agent policy, quota state, the provider directory and the embedding profile.</summary>
public static class GatewayPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers the gateway's Postgres repositories. The usage and agent-policy stores replace the in-memory defaults, as the host
    /// always did. Needs an <c>NpgsqlDataSource</c> in the container, which the host registers from <c>DatabaseConnection</c>.
    /// </summary>
    public static IServiceCollection AddBazaarGatewayPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<AgentModelPolicyRepository>();
        services.TryAddSingleton<QuotaStateRepository>();
        services.TryAddSingleton<GatewayDirectoryRepository>();
        services.TryAddSingleton<IEmbeddingProfile, PostgresEmbeddingProfile>();
        services.Replace(ServiceDescriptor.Singleton<IUsageStore, UsageRepository>());
        services.Replace(ServiceDescriptor.Singleton<IAgentPolicyStore, AgentModelPolicyRepository>());
        return services;
    }
}
