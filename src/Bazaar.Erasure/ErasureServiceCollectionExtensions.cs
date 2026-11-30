using Bazaar.Erasure.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Erasure;

public static class ErasureServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="ErasureCoordinator"/>. The person key eraser (<see cref="IPersonKeyEraser"/>) is a provider and is
    /// composed by the host through <c>AddBazaarErasurePostgres</c> (Bazaar.Erasure.Postgres); the coordinator needs it registered.
    /// Register <see cref="IErasureParticipant"/> implementations before or after this call; the coordinator runs them in the
    /// order they were registered.
    /// </summary>
    public static IServiceCollection AddBazaarErasure(this IServiceCollection services)
    {
        services.TryAddSingleton<ErasureCoordinator>();
        return services;
    }
}
