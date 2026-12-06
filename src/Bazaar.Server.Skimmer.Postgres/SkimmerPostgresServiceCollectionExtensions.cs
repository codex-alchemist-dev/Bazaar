using Bazaar.Server.Skimmer.Data;
using Bazaar.Server.Skimmer.Promotion;
using Bazaar.Server.Skimmer.Shadow;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Skimmer.Postgres;

/// <summary>Registers the Postgres providers of the Skimmer gate (doc 13).</summary>
public static class SkimmerPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="WakeDecisionRepository"/>, <see cref="PostgresShadowDecisionStore"/> as <see cref="IShadowDecisionStore"/> and
    /// <see cref="PgShadowAgentDirectory"/> as <see cref="IShadowAgentDirectory"/> (all TryAdd). Needs an <c>NpgsqlDataSource</c> in the container.
    /// The <c>skimmer</c> component's shadow consumer resolves these, so the host calls this next to the component.
    /// </summary>
    public static IServiceCollection AddBazaarSkimmerPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(sp => new WakeDecisionRepository(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IShadowDecisionStore>(sp => new PostgresShadowDecisionStore(sp.GetRequiredService<WakeDecisionRepository>()));
        services.TryAddSingleton(sp => new GateLabelRepository(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IGateLabelStore>(sp => sp.GetRequiredService<GateLabelRepository>());
        services.TryAddSingleton<IShadowLabelSource>(sp => sp.GetRequiredService<GateLabelRepository>());
        services.TryAddSingleton<IWakeDecisionReader>(sp => sp.GetRequiredService<WakeDecisionRepository>());
        services.TryAddSingleton<IScoredWakeLedger>(sp => sp.GetRequiredService<WakeDecisionRepository>());
        services.TryAddSingleton<ISkimmerRetentionStore>(sp => new SkimmerRetentionRepository(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IShadowAgentDirectory>(sp => new PgShadowAgentDirectory(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}
