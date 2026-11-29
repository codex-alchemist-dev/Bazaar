using Bazaar.Erasure.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Erasure;

public static class LegalHoldRegistration
{
    /// <summary>
    /// Registers the owner-signed hold admin (<see cref="ILegalHoldAdmin"/>). The store (<see cref="ILegalHoldStore"/>) is a provider
    /// and is composed through <c>AddBazaarLegalHoldAdminPostgres</c> (Bazaar.Erasure.Postgres). The host must also register the
    /// owner-signature verifier (<c>AddBazaarApprovals</c>), and the store's own dependencies (see that method).
    /// </summary>
    public static IServiceCollection AddBazaarLegalHoldAdmin(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ILegalHoldAdmin, LegalHoldService>();
        return services;
    }
}
