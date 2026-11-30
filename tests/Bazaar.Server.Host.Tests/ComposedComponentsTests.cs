using Bazaar.Server.Host.Composition;
using Cdax.Core;
using Cdax.Kodo.Modules;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// These components (setup steps, Postgres stores, HTTP and wire parts, agent safety, Athanor; BAZAAR-COMPONENTS section 2.3) are listed in the server distribution manifest. Each one loads in the host's
/// component graph with no hard dependency, and each one starts alone: with nothing else registered it builds a provider and reports its
/// health contract, so a missing neighbour degrades it and never fails the load.
/// </summary>
public sealed class ComposedComponentsTests
{
    public static TheoryData<string> ComponentIds() =>
    [
        "setup-probes",
        "setup-storage",
        "setup-postgres",
        "setup-firstrun-gateway",
        "setup-firstrun-postgres",
        "managed-postgres",
        "sql",
        "presence-postgres",
        "projects-postgres",
        "constellation-postgres",
        "constellation-http",
        "talent-pool-http",
        "wire-schema",
        "diagnostics-adapters",
        "settings-composition",
        "agent-safety",
        "athanor",
        "athanor-wire",
        "athanor-vault",
    ];

    [Fact]
    public void An_optional_component_is_off_by_default_and_no_default_on_component_needs_it()
    {
        var manifests = HostComponents.All.Select(c => c.Manifest).ToList();
        var optional = manifests.Where(m => !m.EnabledByDefault).Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("talent-pool-http", optional);
        Assert.Superset(new HashSet<string> { "athanor", "athanor-wire", "athanor-vault" }, new HashSet<string>(optional.Where(i => i.StartsWith("athanor", StringComparison.Ordinal))));
        Assert.Contains("athanor-wire", optional);
        Assert.DoesNotContain(manifests.Where(m => m.EnabledByDefault), m => m.DependsOn.Any(optional.Contains));
    }

    [Theory]
    [MemberData(nameof(ComponentIds))]
    public void The_host_distribution_lists_the_setup_component_and_the_graph_orders_it(string id)
    {
        var component = Assert.Single(HostComponents.All, c => c.Manifest.Id == id);
                Assert.Contains(id, ComponentGraph.Order(HostComponents.All.Select(c => c.Manifest)).Select(m => m.Id));
    }

    [Theory]
    [MemberData(nameof(ComponentIds))]
    public async Task The_setup_component_starts_alone_and_reports_its_health(string id)
    {
        var component = HostComponents.All.Single(c => c.Manifest.Id == id);
        var services = new ServiceCollection();
        component.AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        var health = Assert.Single(provider.GetServices<IModuleHealth>(), h => h.ModuleId == id);
        var liveness = await health.LivenessAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(liveness);
    }
}
