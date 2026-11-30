using Bazaar.Server.PsychWard.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.PsychWard;

/// <summary>Test-only wiring: the in-memory ward stores stand in for the Postgres provider.</summary>
internal static class InMemoryWardStoreRegistration
{
    public static IServiceCollection AddInMemoryWardStores(this IServiceCollection services)
    {
        services.AddSingleton<IWardStayStore, InMemoryWardStayStore>();
        services.AddSingleton<IVentStore, InMemoryVentStore>();
        return services;
    }
}
