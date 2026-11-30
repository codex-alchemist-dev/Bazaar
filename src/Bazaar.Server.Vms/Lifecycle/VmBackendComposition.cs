using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Ports;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Vms.Lifecycle;

/// <summary>One concrete backend offered to the router, under the key its VMs are stored with.</summary>
/// <param name="Key">The backend key (<see cref="VmBackendKeys"/>).</param>
/// <param name="Create">Builds the backend when the router is resolved.</param>
public sealed record VmBackendRegistration(string Key, Func<IServiceProvider, IVmBackend> Create);

/// <summary>
/// Composition of the VM backend router (doc 16, "VM backend router"). A backend component registers its backend under a named key
/// with <see cref="AddVmBackend"/>. Once every component has registered, <see cref="AddBazaarVmBackendRouter"/> builds the single
/// <see cref="IVmBackend"/> the consumers see. The router reads the operator's <c>Bazaar:Vms:DefaultBackend</c> setting; there is no
/// default and no auto-selection, so a missing, blank or unregistered name fails closed.
/// </summary>
public static class VmBackendComposition
{
    /// <summary>The operator's default backend key for a new VM (<c>hyperv</c>, <c>kvm</c> or <c>windows-sandbox</c>). Unset means creation fails closed.</summary>
    public const string DefaultBackendKey = "Bazaar:Vms:DefaultBackend";

    /// <summary>Registers one backend under its key. Two registrations with the same key are a configuration error and fail the build.</summary>
    public static IServiceCollection AddVmBackend(this IServiceCollection services, string key, Func<IServiceProvider, IVmBackend> create)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(create);
        return services.AddSingleton(new VmBackendRegistration(key, create));
    }

    /// <summary>
    /// Registers the router, the lifecycle service and the control port, when at least one backend is registered. Call it after the
    /// backend components have registered. With no backend, nothing is registered and the agent pauser stays fail closed.
    /// </summary>
    public static IServiceCollection AddBazaarVmBackendRouter(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        if (!services.Any(d => d.ServiceType == typeof(VmBackendRegistration)))
        {
            return services;
        }

        services.TryAddSingleton<IVmBackend>(sp =>
        {
            var backends = new Dictionary<string, IVmBackend>(StringComparer.Ordinal);
            foreach (var registration in sp.GetServices<VmBackendRegistration>())
            {
                if (!backends.TryAdd(registration.Key, registration.Create(sp)))
                {
                    throw new InvalidOperationException($"VM backend '{registration.Key}' is registered twice.");
                }
            }

            var defaultBackend = configuration[DefaultBackendKey];
            return new VmBackendRouter(backends, new VmBackendRouterOptions(string.IsNullOrWhiteSpace(defaultBackend) ? null : defaultBackend));
        });
        services.TryAddSingleton(sp => new VmLifecycleService(
            sp.GetRequiredService<IEnvironmentVmStore>(),
            sp.GetRequiredService<IVmBackend>(),
            sp.GetRequiredService<VmOperationLocks>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<IAgentContainmentCheck>(),
            sp.GetServices<IVmStartGuard>(),
            sp.GetServices<IVmStartedObserver>()));
        services.TryAddSingleton<IVmControl>(sp => new LifecycleVmControl(sp.GetRequiredService<VmLifecycleService>()));
        return services;
    }

    /// <summary>The legacy backend key the backfill uses for rows with no key, from the registrations present at resolve time.</summary>
    public static string? LegacyKeyFrom(IServiceProvider provider) =>
        VmBackendBackfill.LegacyBackendKey(provider.GetServices<VmBackendRegistration>().Select(r => r.Key));
}
