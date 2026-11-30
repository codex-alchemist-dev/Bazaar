using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Company;

/// <summary>
/// The company feature as a Bazaar Component (docs/design/BAZAAR-COMPONENTS.md section 2). Its manifest is declared here so the
/// kernel sees the module. Its services are still registered by the host through the company extensions, so this component
/// registers nothing yet.
/// </summary>
public sealed class CompanyComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "company",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        // The setup steps write audit entries and must not run without the audit trail, so audit is a hard edge (section 4.3, case A).
        DependsOn: ["audit"],
        Provides: ["feature:company"],
        Description: "Company feature: the company profile and owner setup steps. Its services are registered by the host.",
        Tags: ["company", "setup"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        // Behaviour neutral: no registrations move into the component in this change.
    }
}
