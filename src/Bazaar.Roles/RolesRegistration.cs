using Bazaar.Approvals;
using Bazaar.Roles.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Roles;

public static class RolesRegistration
{
    /// <summary>
    /// Registers the service, the checker and the default fail-closed widening gate, which the approval module replaces: the
    /// owner-signed widening gate when an <see cref="IOwnerSignatureVerifier"/> is registered, and the fail-closed deny-all gate when not.
    /// The store is not registered here. Add <c>AddBazaarRolesPostgres</c> (Bazaar.Roles.Postgres) or another <see cref="IRoleStore"/>.
    /// </summary>
    public static IServiceCollection AddBazaarRoles(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IGrantWideningGate, DenyAllWideningGate>();
        services.TryAddSingleton<IGrantWideningGate>(sp =>
            sp.GetService<IOwnerSignatureVerifier>() is { } verifier
                ? new OwnerSignedWideningGate(verifier, sp.GetRequiredService<TimeProvider>(), sp.GetServices<IWideningBiometricCheck>())
                : new DenyAllWideningGate());
        services.TryAddSingleton<IPermissionChecker, PermissionChecker>();
        services.TryAddSingleton<IRoleService, RoleService>();
        return services;
    }
}
