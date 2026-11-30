using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.PsychWard;

/// <summary>
/// The Psych Ward as a Bazaar Component (docs/design/BAZAAR-COMPONENTS.md, doc 26). It registers the ward, the vents and the loop-guard hand-off
/// (<c>AddBazaarPsychWard</c>). The stores are unavailable until <c>psych-ward-postgres</c> binds them, in either order. The host supplies the
/// text sanitizer.
/// </summary>
public sealed class PsychWardComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "psych-ward",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        // The journal writes GC entries only with the GC provisioner and log writer; the stores come from psych-ward-postgres.
        SoftDependsOn: ["gc", "psych-ward-postgres", "loop-guard"],
        Provides: ["feature:psych-ward"],
        Description: "The Psych Ward, where agents that trip a loop guard are sent, along with the vent post feature.",
        Tags: ["agents", "safety"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarPsychWard();
    }
}
