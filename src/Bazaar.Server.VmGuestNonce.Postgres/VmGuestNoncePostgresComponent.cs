using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmGuestNonce.Postgres;

/// <summary>
/// The Postgres provider component of the vm-guest-nonce module. Replaces the guest nonce store with the Postgres store, in either order with the ledger component. It needs an <c>NpgsqlDataSource</c> in the container, supplied by the host.
/// </summary>
public sealed class VmGuestNoncePostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-guest-nonce-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        // Soft: an operator may switch the feature off, and the provider must then idle instead of failing the graph. Every registration here is a
        // Replace or a TryAdd with no competing default, so the order against the feature does not matter.
        DependsOn: [],
        SoftDependsOn: ["vm-guest-nonce"],
        Provides: ["provider:vm-guest-nonce-postgres"],
        Description: "Postgres provider for the VM guest nonce ledger.",
        Tags: ["vm", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarVmGuestNoncePostgres();
    }
}
