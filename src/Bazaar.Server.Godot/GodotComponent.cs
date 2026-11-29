using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Godot;

/// <summary>
/// The headless Godot adapter as a Bazaar Component. Registers <see cref="GodotServiceCollectionExtensions.AddBazaarGodot"/> with its
/// default options. Nothing runs until a consumer resolves the adapter.
/// </summary>
public sealed class GodotComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "godot",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:godot"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddBazaarGodot();
    }
}
