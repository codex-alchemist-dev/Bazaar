#if NET11_0_OR_GREATER
using Bazaar.Server.Modules.Health;
using Bazaar.Server.WebAdmin;
#endif
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Degradation;

/// <summary>
/// Reports which parts of which modules are unavailable because a module they use is not installed or not enabled
/// (docs/design/BAZAAR-COMPONENTS.md section 4.3). Modules work without it: the helpers in <c>Bazaar.Degradation.Abstractions</c>
/// do nothing extra when no registry is present.
/// </summary>
public sealed class DegradationComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "degradation",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:degradation"],
        Description: "Reports module parts that are unavailable because a module they use is missing, as admin health checks.",
        Tags: ["health", "modularity"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
#if NET11_0_OR_GREATER
        services.AddModuleHealth(Manifest);
#endif
        services.TryAddSingleton<DegradedPartsRegistry>();
        services.TryAddSingleton<IDegradedParts>(sp => sp.GetRequiredService<DegradedPartsRegistry>());
#if NET11_0_OR_GREATER
        services.AddSingleton<IAdminHealthSource, DegradationHealthSource>();
#endif
    }
}
