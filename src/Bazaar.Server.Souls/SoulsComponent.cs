using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Souls;

/// <summary>
/// Souls as a Bazaar Component (docs/design/BAZAAR-COMPONENTS.md, doc 07). The component declares the manifest only: the host still registers this feature's services itself, so this
/// adds no behaviour.
/// </summary>
public sealed class SoulsComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "souls",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:souls"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
    }
}
