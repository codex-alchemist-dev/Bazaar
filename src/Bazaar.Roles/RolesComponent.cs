using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Roles;

/// <summary>Roles with floors (docs/design/48-gap-decisions-security-identity.md section 4). SQL lives in the <c>roles</c> migration namespace.</summary>
public sealed class RolesComponent : ICdaxModule
{
    public const string MigrationProvider = "roles";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "roles",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["audit"],
        SoftDependsOn: ["approvals"],
        Provides: ["feature:roles"],
        Description: "Roles with floors. Assigns role grants and answers permission checks, keeping each role within its fixed floors.",
        Tags: ["auth", "security"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddBazaarRoles();
    }
}
