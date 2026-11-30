using Bazaar.RyuseiFuda.Orrery;
using Bazaar.Degradation;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Tests.Components;

/// <summary>
/// RyuseiFuda's schedule component (doc 38, layer 2) resolves services from the GC log and the audit log at registration
/// and at run time. Those reads must be declared in its manifest, or the kernel starts it without the components it needs.
/// Audit doc 40, section 3.
/// </summary>
public sealed class RyuseiScheduleDependencyTests
{
    private sealed class StubComponent(ComponentManifest manifest) : ICdaxModule
    {
        public ComponentManifest Manifest { get; } = manifest;

        public void AddServices(IServiceCollection services, IConfiguration configuration)
        {
        }
    }

    [Fact]
    public void Ryusei_hard_depends_on_kanban_and_audit_and_softly_on_gc()
    {
        var manifest = RyuseiScheduleComponent.ManifestDefinition;

        Assert.Contains("kanban", manifest.DependsOn);
        Assert.Contains("audit", manifest.DependsOn);
        Assert.DoesNotContain("gc", manifest.DependsOn);
        Assert.Contains("gc", manifest.Soft);
    }

    [Fact]
    public void Ryusei_degrades_instead_of_refusing_to_start_when_its_gc_component_is_disabled()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Cdax:Modules:gc:Enabled"] = "false" })
            .Build();
        var components = new ICdaxModule[]
        {
            new StubComponent(new ComponentManifest("gc", "0.1.0", ComponentKind.Feature, [], [])),
            new StubComponent(new ComponentManifest("audit", "0.1.0", ComponentKind.Feature, [], [])),
            new StubComponent(new ComponentManifest("kanban", "0.1.0", ComponentKind.Feature, [], [])),
            new RyuseiScheduleComponent(),
        };

        var services = new ServiceCollection();
        services.AddCdaxModules(configuration, components);

        // The event listener is an idle hosted service, not a crash, and the need is declared so health can show it.
        using var provider = services.BuildServiceProvider();
        Assert.Contains(provider.GetServices<DegradationNeed>(), n => n.Module == "ryusei" && n.Part == "event-listener");
        Assert.All(provider.GetServices<IHostedService>(), h => Assert.NotNull(h));
    }
}
