using Bazaar.Degradation;
using Bazaar.Roles.Abstractions;
using Bazaar.Server.Biometric;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Roles.Biometric;

public static class RolesBiometricRegistration
{
    /// <summary>
    /// Registers the biometric widening check. Once it is registered every widening also needs a valid assertion. Without the biometric
    /// module (no <see cref="IBiometricAssertionVerifier"/>) the check refuses every widening instead of failing at start-up, so the
    /// gate fails closed and never lets a widening through unchecked.
    /// </summary>
    public static IServiceCollection AddBazaarRolesBiometric(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        Type[] needs = [typeof(IBiometricAssertionVerifier)];
        services.TryAddSingleton(TimeProvider.System);
        services.AddDegradationNeed("roles-biometric", "widening-check", needs);
        services.AddSingleton<IWideningBiometricCheck>(sp =>
            sp.Missing("roles-biometric", "widening-check", needs) is { } degraded
                ? new UnavailableBiometricWideningCheck(degraded)
                : new BiometricWideningCheck(sp.GetRequiredService<IBiometricAssertionVerifier>(), sp.GetRequiredService<TimeProvider>()));
        return services;
    }
}
