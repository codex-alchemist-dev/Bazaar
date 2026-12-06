using Bazaar.Install.Abstractions;
using Bazaar.Install.Trust;
using Bazaar.ModulePermissions;
using Bazaar.ModulePermissions.Audit;
using Bazaar.Server.ModuleHost;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Host.Composition;

public static class ModuleHostCompositionExtensions
{
    /// <summary>
    /// Wires the module host (doc 48 section 1): the permission gate with its audited denial sink, the package signature verifier,
    /// and the activation host with its health poller. The install store comes from <c>AddBazaarModuleManagerPostgres</c>, which
    /// the host calls first. Call after
    /// <c>AddCdaxModules</c>, so the activation service starts after the component graph, and after the shared
    /// shared database data source and the audit log are registered.
    /// <para>
    /// The trust store and the owner approval verifier below are fail-closed fallbacks (a store that trusts no key, a verifier that refuses
    /// everything). The host components <c>install-postgres</c> (durable publisher keys) and <c>install-owner-approval</c> (owner device
    /// key registry) register the real ones, and replace these whatever the order. There is no package source yet, so until one is
    /// composed every module is reported not packaged and nothing is in force.
    /// </para>
    /// </summary>
    public static IServiceCollection AddBazaarModuleHostWiring(this IServiceCollection services, IEnumerable<ComponentManifest> manifests)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(manifests);

        services.AddBazaarModulePermissionAudit();
        services.AddBazaarModulePermissions();
        services.TryAddSingleton<ITrustedKeyStore, EmptyTrustedKeyStore>();
        services.TryAddSingleton<IModuleSignatureVerifier, EcdsaModuleSignatureVerifier>();
        services.TryAddSingleton<IOwnerApprovalVerifier, DenyAllOwnerApprovalVerifier>();
        return services.AddBazaarModuleHost(manifests);
    }
}
