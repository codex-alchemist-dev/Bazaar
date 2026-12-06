using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmGuestNonce;

/// <summary>
/// The guest nonce component (doc 16 "Guest nonce", PROPOSED). It registers the ledger and the guest link provisioner
/// (<see cref="VmGuestNonceRegistration.AddBazaarVmGuestNonce"/>). It registers no store: <c>vm-guest-nonce-postgres</c> supplies it, so resolving the
/// ledger without one fails instead of keeping nonces in memory.
/// </summary>
public sealed class VmGuestNonceComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-guest-nonce",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["vms"],
        Provides: ["feature:vm-guest-nonce"],
        Description: "Issues one-time nonces that agent VM guests use to prove their identity to the server.",
        Tags: ["vm", "security"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarVmGuestNonce();
    }
}
