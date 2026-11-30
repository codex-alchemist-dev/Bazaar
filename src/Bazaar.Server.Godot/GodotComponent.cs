using Bazaar.Contracts.Engines;
using Bazaar.Server.Godot.Abstractions;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Godot;

/// <summary>
/// The Godot adapter as a Bazaar Component (docs/design/20-engine-integration-api.md, Godot adapter). It registers
/// <see cref="Abstractions.IGodotAdapter"/> and the adapter's <see cref="EngineManifest"/>, built from the same options the adapter
/// uses, so the Engines capability registry lists the binary and build variant that really run.
/// </summary>
public sealed class GodotComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "godot",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["engines"],
        Provides: ["feature:godot"],
        Description: "Headless Godot adapter: build check, import, export, scripted tests and script checks, run without a GUI.",
        Tags: ["engine", "godot"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.AddBazaarGodot();
        services.AddSingleton(sp => GodotAdapterManifest.Create(sp.GetRequiredService<GodotAdapterOptions>()));
    }
}
