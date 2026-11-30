using Bazaar.Server.Modules.Health;
using Bazaar.Server.Wire.Discovery;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Wire;

/// <summary>
/// The wire protocol as a Bazaar Component (docs/design/BAZAAR-COMPONENTS.md, doc 02). The component declares the manifest only: the host still registers this feature's services itself, so this
/// adds no behaviour.
/// </summary>
public sealed class WireComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "wire",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:wire"],
        Description: "Wire protocol feature: the message contracts between server and clients; the host still registers its services.",
        Tags: ["wire"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest,
            ModuleProbe.Resolves<IWireDiscoveryContribution>("discovery"));
        // The JSON floor codec lives in Bazaar.Contracts and is registered by AddBazaarWire; this module advertises it (doc 90 section 6).
        services.AddSingleton<IWireDiscoveryContribution>(new JsonDiscoveryContribution());
    }
}

/// <summary>Adds the floor codec <c>json</c> to the discovery route.</summary>
internal sealed class JsonDiscoveryContribution : IWireDiscoveryContribution
{
    public IReadOnlyList<string> Transports { get; } = [];

    public IReadOnlyList<string> Codecs { get; } = ["json"];
}
