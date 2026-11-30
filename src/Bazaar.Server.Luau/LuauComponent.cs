using Bazaar.Contracts.Engines;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Luau;

/// <summary>
/// The Luau static-check adapter as a Bazaar Component (docs/design/20-engine-integration-api.md, Roblox adapter, headless path).
/// It registers <see cref="Abstractions.ILuauChecker"/> and the adapter's <see cref="EngineManifest"/>, which the Engines capability
/// registry reads. Roblox Studio never runs here: only headless checks and Rojo file sync do.
/// </summary>
public sealed class LuauComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "luau",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["engines"],
        Provides: ["feature:luau"],
        Description: "Headless Luau static checks (luau-analyze, Selene, StyLua) for Roblox code, run on the server host or agent VM.",
        Tags: ["engine", "roblox"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.AddBazaarLuau();
        services.AddSingleton(_ => LuauAdapterManifest.Create());
    }
}
