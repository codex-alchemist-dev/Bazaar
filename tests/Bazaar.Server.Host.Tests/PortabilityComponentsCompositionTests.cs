using Bazaar.Server.Host.Composition;
using Cdax.Core;
using Cdax.Kodo.Modules;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// The Portability importers, the parser sandbox with its two confinement providers, and the Kanban import target are components in the
/// server distribution (BAZAAR-COMPONENTS 2.3), not hand-wired in the host. All ten are optional: off until the operator turns them on.
/// Each starts alone and reports its health; the OS providers stay in the list on every system and register nothing off their own.
/// </summary>
public sealed class PortabilityComponentsCompositionTests
{
    public static TheoryData<string> Ids() =>
    [
        "portability-importer-chatlog",
        "portability-importer-docx",
        "portability-importer-milanote",
        "portability-importer-miro",
        "portability-importer-obsidian",
        "portability-importer-trello",
        "portability-kanban-target-ryusei-fuda",
        "portability-sandbox",
        "portability-sandbox-linux",
        "portability-sandbox-windows",
    ];

    [Theory]
    [MemberData(nameof(Ids))]
    public void The_component_is_listed_optional_and_ordered(string id)
    {
        var manifests = HostComponents.All.Select(c => c.Manifest).ToList();
        var manifest = Assert.Single(manifests, m => m.Id == id);
        Assert.False(manifest.EnabledByDefault);
        Assert.Contains(id, ComponentGraph.Order(manifests).Select(m => m.Id));
        Assert.DoesNotContain(manifests.Where(m => m.EnabledByDefault), m => m.DependsOn.Contains(id));
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public async Task The_component_starts_alone_and_reports_its_health(string id)
    {
        var component = HostComponents.All.Single(c => c.Manifest.Id == id);
        var services = new ServiceCollection();
        component.AddServices(services, new ConfigurationBuilder().Build());
        var offItsSystem = (id.EndsWith("-linux", StringComparison.Ordinal) && !OperatingSystem.IsLinux())
                           || (id.EndsWith("-windows", StringComparison.Ordinal) && !OperatingSystem.IsWindows());
        if (offItsSystem)
        {
            // The entry stays in the list for the graph. Off its system it registers only the manifest-derived health
            // contract (doc 46 section 10), so the activation host reports it as unavailable instead of failing.
            var only = Assert.Single(services);
            Assert.Equal(typeof(IModuleHealth), only.ServiceType);
            return;
        }

        using var provider = services.BuildServiceProvider();

        var health = Assert.Single(provider.GetServices<IModuleHealth>(), h => h.ModuleId == id);
        Assert.NotNull(await health.LivenessAsync(TestContext.Current.CancellationToken));
    }
}
