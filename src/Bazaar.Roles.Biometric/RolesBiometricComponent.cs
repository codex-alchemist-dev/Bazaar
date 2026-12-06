using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Roles.Biometric;

/// <summary>The biometric layer of the owner-signed grant widening gate (docs/design/48-gap-decisions-security-identity.md section 8.1).</summary>
public sealed class RolesBiometricComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "roles-biometric",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["roles"],
        // Without biometric every widening is refused (the check fails closed); roles stays hard because nothing else consumes the check.
        SoftDependsOn: ["biometric"],
        Provides: ["feature:roles-biometric"],
        Description: "Adds a device biometric check on top of the owner-signed gate that widens a role's grants.",
        Tags: ["auth", "security"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddBazaarRolesBiometric();
    }
}
