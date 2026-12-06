using Bazaar.Degradation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.TalentPool;

/// <summary>Dependency injection for the Talent Pool.</summary>
public static class TalentPoolRegistration
{
    /// <summary>
    /// Registers <see cref="ITalentPool"/>. The host must register <see cref="ITalentModelWhitelist"/>,
    /// <see cref="ITalentToolGrantApproval"/>, <see cref="ITalentInstantiator"/>, the Council hiring services
    /// (<c>AddBazaarCouncilHiring</c>) and <c>IHireDecisionStore</c>. A store defaults to the in-memory one.
    /// </summary>
    public static IServiceCollection AddBazaarTalentPool(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        // No database, no template library: the stand-in lists nothing and refuses a new version, and health names the missing
        // database until the Postgres provider replaces it (owner, 2026-12-06). InMemoryTalentTemplateStore is a test fake only.
        services.TryAddSingleton<ITalentTemplateStore>(sp => new UnavailableTalentTemplateStore(
            DatabaseDegradation.Report(sp, TalentPoolDegradation.Module, "template-store", "Talent Pool Postgres")));
        services.TryAddSingleton<ITalentPool, TalentPoolService>();
        return services;
    }
}
