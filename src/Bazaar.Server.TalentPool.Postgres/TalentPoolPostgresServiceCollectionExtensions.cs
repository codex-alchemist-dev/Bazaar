using Bazaar.Degradation;
using Bazaar.Server.Council.Hiring;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.TalentPool.Postgres;

/// <summary>Registers the Postgres stores of the Talent Pool.</summary>
public static class TalentPoolPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers the durable Talent Pool stores: <see cref="ITalentTemplateStore"/> (replaces the refusing default that
    /// <c>AddBazaarTalentPool</c> adds (with no data source the stand-in stays and health names the missing database), so the order of the two calls does not matter), <see cref="IHireDecisionStore"/>,
    /// <see cref="ITalentToolGrantApproval"/> and <see cref="IToolGrantRecorder"/>. Needs an <c>NpgsqlDataSource</c> and a <c>TimeProvider</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarTalentPoolPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<ITalentTemplateStore>(sp =>
            sp.GetService<NpgsqlDataSource>() is { } dataSource
                ? new PostgresTalentTemplateStore(dataSource)
                : new UnavailableTalentTemplateStore(DatabaseDegradation.Report(sp, TalentPoolDegradation.Module, "template-store", "Talent Pool Postgres"))));
        services.TryAddSingleton<IHireDecisionStore>(sp => new PostgresHireDecisionStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton(sp => new PostgresToolGrantApproval(sp.GetRequiredService<NpgsqlDataSource>(), sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IToolGrantRecorder>(sp => sp.GetRequiredService<PostgresToolGrantApproval>());
        services.TryAddSingleton<ITalentToolGrantApproval>(sp => sp.GetRequiredService<PostgresToolGrantApproval>());
        return services;
    }
}
