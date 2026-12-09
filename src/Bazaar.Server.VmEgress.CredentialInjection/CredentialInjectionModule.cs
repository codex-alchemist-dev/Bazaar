using Bazaar.Secrets;
using Bazaar.Server.CredentialBroker;
using Bazaar.Server.Identity.Leases;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.VmEgress.CredentialInjection;

/// <summary>Composition for the lease-to-proxy credential adapter (doc 14, doc 16 WP9).</summary>
public static class CredentialInjectionModule
{
    /// <summary>
    /// Registers <see cref="LeaseInjectionCredentialSource"/> as the proxy's credential source and grants it the one secret read it needs.
    /// Parts it depends on are looked up when used, so a host without them still starts; injection then answers "none" or refuses.
    /// </summary>
    public static IServiceCollection AddBazaarVmEgressCredentialInjection(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IProxyCredentialSource>(sp => new LeaseInjectionCredentialSource(
            () => sp.GetService<ICredentialLeaseStore>(),
            () => sp.GetService<ICredentialBroker>(),
            () => sp.GetService<ISecretStore>(),
            () => sp.GetService<IEgressRequestTaintSource>(),
            sp.GetRequiredService<TimeProvider>()));

        var existing = services.LastOrDefault(d => d.ServiceType == typeof(ISecretPolicy));
        if (existing is not null)
        {
            services.Remove(existing);
        }

        services.AddSingleton<ISecretPolicy>(sp =>
        {
            ISecretPolicy inner = existing switch
            {
                null => new DenyAll(),
                { ImplementationInstance: ISecretPolicy instance } => instance,
                { ImplementationFactory: { } factory } => (ISecretPolicy)factory(sp),
                { ImplementationType: { } type } => (ISecretPolicy)ActivatorUtilities.CreateInstance(sp, type),
                _ => new DenyAll(),
            };
            return new InjectionSecretPolicy(inner);
        });
        return services;
    }

    private sealed class DenyAll : ISecretPolicy
    {
        public Task<bool> AllowsAsync(string component, SecretScope scope, SecretName? name, SecretPurpose purpose, CancellationToken ct) => Task.FromResult(false);
    }
}
