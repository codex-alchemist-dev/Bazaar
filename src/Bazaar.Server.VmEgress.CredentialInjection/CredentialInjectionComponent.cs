using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmEgress.CredentialInjection;

/// <summary>The adapter between the credential broker's injection leases and the egress proxy (doc 14 "Injection beyond cookies", PROPOSED).</summary>
public sealed class CredentialInjectionComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-egress-credential-injection",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: [],
        // Without the broker, the secret store or the taint reader there is nothing to inject, and a request with a live lease is refused.
        SoftDependsOn: ["vm-egress", "credential-broker", "security", "identity", "secrets"],
        Provides: ["feature:vm-egress-credential-injection"],
        Description: "Adapter that lets the egress proxy inject credentials leased through the broker.",
        Tags: ["vm", "egress", "credentials"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarVmEgressCredentialInjection();
    }
}
