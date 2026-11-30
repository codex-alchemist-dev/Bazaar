using Cdax.Setup;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Company;

/// <summary>Registers the company profile and owner steps. The stores they need are registered by the provider: <c>AddCompanyPostgres</c> in <c>Bazaar.Server.Company.Postgres</c>.</summary>
public static class CompanyServiceCollectionExtensions
{
    /// <summary>Adds both steps as <see cref="ISetupStep"/>. The caller registers <see cref="ICompanyProfileStore"/>, <see cref="IOwnerStore"/> and an <c>IAuditLog</c>.</summary>
    public static IServiceCollection AddCompanySetup(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<ISetupStep>(sp => new CompanyProfileStep(
            sp.GetRequiredService<ICompanyProfileStore>(), sp.GetRequiredService<Bazaar.Server.Security.Audit.IAuditLog>(), sp.GetService<TimeProvider>()));
        services.AddSingleton<ISetupStep>(sp => new OwnerStep(
            sp.GetRequiredService<IOwnerStore>(), sp.GetRequiredService<Bazaar.Server.Security.Audit.IAuditLog>(), sp.GetService<TimeProvider>(), sp.GetService<IOwnerRoleGrant>()));
        return services;
    }
}
