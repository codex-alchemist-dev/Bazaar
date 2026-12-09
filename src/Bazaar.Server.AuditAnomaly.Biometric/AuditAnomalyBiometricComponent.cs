using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.AuditAnomaly.Biometric;

/// <summary>The owner biometric check for undoing an anomaly containment (docs/design/48-gap-decisions-security-identity.md sections 5.6 and 8).</summary>
public sealed class AuditAnomalyBiometricComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "audit-anomaly-biometric",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["audit-anomaly"],
        SoftDependsOn: ["biometric"],
        EnabledByDefault: false,
        Provides: ["feature:audit-anomaly-biometric"],
        Description: "Requires the owner's device biometric before an anomaly containment that is still in force can be undone.",
        Tags: ["audit", "security", "auth", "optional"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddBazaarAuditAnomalyBiometric();
    }
}
