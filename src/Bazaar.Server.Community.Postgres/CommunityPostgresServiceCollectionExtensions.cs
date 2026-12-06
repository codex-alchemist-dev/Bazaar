using Bazaar.Server.Community.Actions;
using Bazaar.Server.Community.Drafts;
using Bazaar.Server.Community.Observatory;
using Bazaar.Server.Community.Policy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Community.Postgres;

/// <summary>Registers the Postgres-backed Community stores.</summary>
public static class CommunityPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Postgres stores of the Community component (TryAdd): the policy source over <c>platform_policy</c>, the Observatory
    /// log reader, the draft store (doc 36 WP8), and the action SQL behind <see cref="CommunityActionStore"/>. Each is lazy over the
    /// shared <c>NpgsqlDataSource</c>, so the container needs one. The component works without these; its routes answer 503 instead.
    /// </summary>
    public static IServiceCollection AddBazaarCommunityPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(sp => new PlatformPolicyLoader(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<ICommunityPolicySource>(sp => new PlatformPolicySource(sp.GetRequiredService<PlatformPolicyLoader>()));
        services.TryAddSingleton<ICommunityLogReader>(sp => new NpgsqlCommunityLogReader(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<ICommunityDraftStore>(sp => new NpgsqlCommunityDraftStore(sp.GetRequiredService<NpgsqlDataSource>()));
        // The action body is sealed (doc 63 section 9, class A): resolving the action SQL needs the column sealer, and fails closed without it.
        services.TryAddSingleton<ICommunityActionSql>(sp => new NpgsqlCommunityActionSql(sp.GetRequiredService<NpgsqlDataSource>(), (Bazaar.Server.ColumnSeal.IColumnSealer)sp.GetRequiredService(typeof(Bazaar.Server.ColumnSeal.IColumnSealer))));
        return services;
    }
}
