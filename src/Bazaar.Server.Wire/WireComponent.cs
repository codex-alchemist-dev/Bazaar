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
    }
}
