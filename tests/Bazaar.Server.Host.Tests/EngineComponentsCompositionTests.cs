using Bazaar.Server.EngineDispatch;
using Bazaar.Server.Engines.Abstractions;
using Bazaar.Server.Godot;
using Bazaar.Server.Godot.Abstractions;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Luau;
using Bazaar.Server.Luau.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests;

/// <summary>The Host lists the engine dispatch, Luau and Godot components, and the three compose in one container.</summary>
public sealed class EngineComponentsCompositionTests
{
    [Fact]
    public void Host_lists_the_engine_dispatch_luau_and_godot_components()
    {
        Assert.Single(HostComponents.All.OfType<EngineDispatchComponent>());
        Assert.Single(HostComponents.All.OfType<LuauComponent>());
        Assert.Single(HostComponents.All.OfType<GodotComponent>());
    }

    [Fact]
    public void Engine_components_compose_together_without_sharing_a_process_runner()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();
        new EngineDispatchComponent().AddServices(services, configuration);
        new LuauComponent().AddServices(services, configuration);
        new GodotComponent().AddServices(services, configuration);

        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.IsType<LuauChecker>(provider.GetRequiredService<ILuauChecker>());
        Assert.IsType<GodotAdapter>(provider.GetRequiredService<IGodotAdapter>());
        Assert.Null(provider.GetService<IProcessRunner>());
        Assert.Equal(["execute_luau", "http_get"], provider.GetServices<IEngineEgressRule>().Select(r => r.ToolName).Order());
    }
}
