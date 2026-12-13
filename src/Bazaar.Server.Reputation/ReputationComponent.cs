using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Reputation;

/// <summary>
/// The reputation module. Declares identity and edges; the blind review packet builder is registered here (doc 11, "Review packet"), the rest by host composition.
/// </summary>
public sealed class ReputationComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "reputation",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:reputation"],
        Description: "Reputation: combines peer reviews and hard outcomes into an agent's standing, with outcomes weighted higher.",
        Tags: ["agents", "company"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton<IReviewPacketBuilder>(sp => new BlindReviewPacketBuilder(sp.GetService<TimeProvider>()));
    }
}
