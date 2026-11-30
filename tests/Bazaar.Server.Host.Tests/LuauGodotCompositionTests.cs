using Bazaar.Contracts.Engines;
using Bazaar.Server.Engines.Abstractions;
using Bazaar.Server.Engines.Registry;
using Bazaar.Server.Godot;
using Bazaar.Server.Godot.Abstractions;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Luau;
using Bazaar.Server.Luau.Abstractions;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// The host loads the headless Luau and Godot engine components (docs/design/20, headless engine checks). Both register into the
/// Engines capability registry, and the checkers resolve through the host, not only through their own extension methods.
/// </summary>
public sealed class LuauGodotCompositionTests
{
    private static readonly string[] _componentIds = ["luau", "godot"];

    [Fact]
    public void Luau_and_godot_components_are_listed_once_and_after_the_engines_registry()
    {
        var manifests = HostComponents.All.Select(c => c.Manifest).ToList();
        foreach (var id in _componentIds)
        {
            Assert.Single(manifests, m => m.Id == id);
        }

        var ordered = ComponentGraph.Order(manifests).Select(m => m.Id).ToList();
        foreach (var id in _componentIds)
        {
            Assert.True(ordered.IndexOf("engines") < ordered.IndexOf(id), $"engines must come before {id}.");
        }
    }

    [Fact]
    public void The_host_resolves_the_luau_checker_and_the_godot_adapter()
    {
        using var host = BuildHost();

        Assert.IsType<LuauChecker>(host.Services.GetRequiredService<ILuauChecker>());
        Assert.IsType<GodotAdapter>(host.Services.GetRequiredService<IGodotAdapter>());
    }

    [Fact]
    public void The_engine_registry_lists_both_engines_by_capability()
    {
        using var host = BuildHost();
        var registry = host.Services.GetRequiredService<EngineCapabilityRegistry>();

        Assert.NotNull(registry.Find("roblox"));
        Assert.NotNull(registry.Find("godot"));
        Assert.Equal(["godot", "roblox"], registry.AdaptersWithCapability(EngineCapability.ScriptCheck));
        Assert.Contains(EngineCapability.Import, registry.Find("godot")!.Capabilities);
        Assert.False(registry.Find("roblox")!.NeedsGuiHost);
        Assert.False(registry.Find("godot")!.NeedsGuiHost);
    }

    [Fact]
    public void Each_engine_resolves_its_own_process_runner()
    {
        using var host = BuildHost();

        var luau = host.Services.GetRequiredKeyedService<IProcessRunner>(LuauServiceCollectionExtensions.ProcessRunnerKey);
        var godot = host.Services.GetRequiredKeyedService<IProcessRunner>(GodotServiceCollectionExtensions.ProcessRunnerKey);

        Assert.IsType<SystemLuauToolRunner>(luau);
        Assert.IsType<SystemGodotProcessRunner>(godot);
        Assert.NotSame(luau, godot);
    }

    [Fact]
    public void The_engine_registry_is_one_instance_per_host()
    {
        using var host = BuildHost();

        Assert.Same(
            host.Services.GetRequiredService<EngineCapabilityRegistry>(),
            host.Services.GetRequiredService<EngineCapabilityRegistry>());
    }

    private static IHost BuildHost()
    {
        // Process-wide and unique to this class: the secrets resolve when a service first needs them, after Build returns.
        const string dbEnv = "BAZAAR_HOST_LUAU_GODOT_TEST_DB";
        const string tokenEnv = "BAZAAR_HOST_LUAU_GODOT_TEST_TOKEN";
        Environment.SetEnvironmentVariable(dbEnv, "Host=localhost;Database=unused");
        Environment.SetEnvironmentVariable(tokenEnv, "dev-secret-for-graph-test");

        var values = new Dictionary<string, string?>
        {
            ["Bazaar:Host:DataRoot"] = Path.Combine(Path.GetTempPath(), "bazaar-host-luau-godot-" + Guid.NewGuid().ToString("N")),
            ["Bazaar:Host:DatabaseConnectionReference"] = "env:" + dbEnv,
            ["Bazaar:DevAuth:Enabled"] = "true",
            ["Bazaar:DevAuth:TokenSecret"] = "env:" + tokenEnv,
        };

        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(values);
        builder.Services.AddBazaarHostApplication(builder.Configuration);
        return builder.Build();
    }
}
