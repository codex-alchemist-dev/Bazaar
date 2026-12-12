using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CompanyGrowth;

/// <summary>
/// Growing the company at run time (docs/design/45 section 1.15b, PROPOSED): the owner's routes to add an agent and to open a chat after setup.
/// It holds no store and no tool; every write goes through the Talent Pool and the GC module.
/// </summary>
public sealed class CompanyGrowthComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "company-growth",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        // Without talent-pool or gc the matching route answers 503 unavailable; without http-auth no route is guarded, so none runs.
        SoftDependsOn: ["talent-pool", "gc", "http-auth", "agent-turns"],
        Provides: ["feature:company-growth"],
        Description: "The owner adds an agent and opens a group chat at run time, after setup, with no plan apply.",
        Tags: ["company", "agents", "http"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, CompanyGrowthEndpoints>();
        services.AddModuleHealth(Manifest);
    }
}
