using Bazaar.Server.Council.Data;
using Bazaar.Server.Council.Health;
using Bazaar.Server.Council.Service;
using Bazaar.Server.Health;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Council.Postgres;

/// <summary>
/// Registers the Council's Npgsql adapters: <see cref="ICouncilStore"/> over the shared <see cref="NpgsqlDataSource"/>, and the
/// Council health fact and project sources (doc 25). The host calls this next to <c>CouncilComponent</c>. It needs an
/// <see cref="ICouncilReasoningCipher"/> and a <see cref="NpgsqlDataSource"/> in the container; both resolve when first requested.
/// </summary>
public static class CouncilPostgresRegistration
{
    /// <summary>Registers the Council store and health sources. <c>TryAdd</c>, so a host or test can replace any of them.</summary>
    public static IServiceCollection AddBazaarCouncilPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ICouncilStore>(sp => new CouncilStore(
            sp.GetRequiredService<NpgsqlDataSource>(),
            sp.GetRequiredService<ICouncilReasoningCipher>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHealthFactSource, CouncilHealthFactSource>(sp =>
            new CouncilHealthFactSource(sp.GetRequiredService<NpgsqlDataSource>())));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHealthProjectSource, CouncilHealthProjectSource>(sp =>
            new CouncilHealthProjectSource(sp.GetRequiredService<NpgsqlDataSource>())));
        return services;
    }
}
