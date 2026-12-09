using Bazaar.Degradation;
using Bazaar.Server.Biometric;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.AuditAnomaly.Biometric;

public static class AuditAnomalyBiometricRegistration
{
    /// <summary>
    /// Registers the owner biometric check for containment undo. Without <see cref="IBiometricAssertionVerifier"/> or an
    /// <see cref="IUndoAssertionSource"/> the check refuses every undo of a live containment instead of failing at start-up.
    /// </summary>
    public static IServiceCollection AddBazaarAuditAnomalyBiometric(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        Type[] needs = [typeof(IBiometricAssertionVerifier), typeof(IUndoAssertionSource)];
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<AmbientUndoAssertionSource>();
        services.TryAddSingleton<IUndoAssertionSource>(sp => sp.GetRequiredService<AmbientUndoAssertionSource>());
        services.AddDegradationNeed("audit-anomaly-biometric", "undo-check", needs);
        services.Replace(ServiceDescriptor.Singleton<IBiometricCheck>(sp =>
            sp.Missing("audit-anomaly-biometric", "undo-check", needs) is { } degraded
                ? new UnavailableUndoBiometricCheck(degraded)
                : new OwnerBiometricUndoCheck(
                    sp.GetRequiredService<IUndoAssertionSource>(),
                    sp.GetRequiredService<IBiometricAssertionVerifier>(),
                    sp.GetRequiredService<TimeProvider>())));
        return services;
    }
}
