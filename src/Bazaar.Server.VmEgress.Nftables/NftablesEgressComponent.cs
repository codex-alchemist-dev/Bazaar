using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmEgress.Nftables;

/// <summary>
/// The nftables egress enforcer as a Bazaar Component (doc 16 WP9, layer 1; PROPOSED). It replaces the single <c>IEgressEnforcer</c> slot
/// with <see cref="NftablesEgressEnforcer"/> when the host composes a target resolver, and stays the fail-closed unavailable enforcer
/// otherwise. Live behaviour is UNVERIFIED until the NUC <c>Category=Hyperv</c> run.
/// </summary>
public sealed class NftablesEgressComponent : ICdaxModule
{
    /// <summary>The manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-egress-nftables",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["vm-egress"],
        SoftDependsOn: ["vm-egress-enforcers"],
        Provides: ["vm-egress:enforcer-nftables"],
        Description: "nftables egress enforcer that filters agent VM outbound traffic on Linux hosts.",
        Tags: ["vm", "security"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddBazaarVmEgressNftables();
    }
}
