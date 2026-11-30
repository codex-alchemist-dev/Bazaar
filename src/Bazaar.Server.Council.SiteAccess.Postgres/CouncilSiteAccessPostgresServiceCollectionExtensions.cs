using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Council.SiteAccess.Postgres;

/// <summary>Registers the durable site triage store. The caller registers the shared <see cref="NpgsqlDataSource"/> first.</summary>
public static class CouncilSiteAccessPostgresServiceCollectionExtensions
{
    /// <summary>Registers <see cref="PostgresSiteTriageStore"/> as <see cref="ISiteTriageStore"/>, replacing any earlier registration.</summary>
    public static IServiceCollection AddBazaarCouncilSiteAccessPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<ISiteTriageStore, PostgresSiteTriageStore>());
        return services;
    }
}
