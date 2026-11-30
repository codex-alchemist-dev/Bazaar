using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.PsychWard;

/// <summary>
/// The Psych Ward as a Bazaar Component (docs/design/BAZAAR-COMPONENTS.md, doc 26). The component declares the manifest only: the host still registers this feature's services itself, so this
/// adds no behaviour.
/// </summary>
public sealed class PsychWardComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "psych-ward",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:psych-ward"],
        Description: "The Psych Ward, where agents that trip a loop guard are sent, along with the vent post feature.",
        Tags: ["agents", "safety"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
    services.AddModuleHealth(Manifest);
    }
}
