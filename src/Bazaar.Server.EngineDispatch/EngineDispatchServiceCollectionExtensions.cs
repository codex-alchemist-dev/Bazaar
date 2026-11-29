using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.EngineDispatch;

public static class EngineDispatchServiceCollectionExtensions
{
    /// <summary>
    /// Registers the egress rules this project owns (<c>http_get</c>). The dispatcher itself is registered by the relay, which supplies
    /// its seams; every rule any module registers here is handed to it.
    /// </summary>
    public static IServiceCollection AddBazaarEngineDispatch(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IEngineEgressRule, HttpGetEgressRule>();
        return services;
    }
}
