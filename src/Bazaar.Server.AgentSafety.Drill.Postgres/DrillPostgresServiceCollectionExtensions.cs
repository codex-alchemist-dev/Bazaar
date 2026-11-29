using Bazaar.Server.AgentSafety.Drill.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.AgentSafety.Drill.Postgres;

/// <summary>Registers the durable drill result store. Expects the shared <c>NpgsqlDataSource</c> to be registered already.</summary>
public static class DrillPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Replaces the drill's in-memory result store with the Postgres one. It replaces rather than TryAdds, so the durable store
    /// wins whether it is registered before or after <c>AddBazaarKillSwitchDrill</c>.
    /// </summary>
    public static IServiceCollection AddBazaarKillSwitchDrillPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.RemoveAll<IDrillResultStore>();
        services.AddSingleton<IDrillResultStore, PostgresDrillResultStore>();
        return services;
    }
}
