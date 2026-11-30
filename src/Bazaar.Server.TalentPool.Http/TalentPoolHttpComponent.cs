using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.TalentPool.Http;

/// <summary>The Talent Pool HTTP provider component manifest. The host maps its routes through its existing endpoint methods; this class declares the manifest and registers nothing.</summary>
public sealed class TalentPoolHttpComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "talent-pool-http",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        // Hard: the routes are an adapter over the Talent Pool and cannot answer without it.
        DependsOn: ["talent-pool"],
        Provides: ["talent-pool:provider:http"],
        // Soft: the hire standing and the pending grants read the Council hiring store (docs/design/BAZAAR-COMPONENTS.md section 4.3).
        SoftDependsOn: ["council"],
        Description: "HTTP provider that maps the Talent Pool routes, including the tool-grant routes.",
        Tags: ["agents", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
