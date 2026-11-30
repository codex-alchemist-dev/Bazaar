using Cdax.Core;

namespace Bazaar.Server.Modularity.Tests;

/// <summary>A hard edge to a module the host does not load would stop the whole host from starting, so every hard target must be loaded.</summary>
public sealed class HostGraphTests
{
    [Fact]
    public void Every_hard_dependency_is_a_module_the_host_loads()
    {
        var ids = ModuleHarness.All.Select(m => m.Manifest.Id).ToHashSet(StringComparer.Ordinal);
        var unknown = ModuleHarness.All
            .SelectMany(m => m.Manifest.DependsOn.Where(d => !ids.Contains(d)).Select(d => $"{m.Manifest.Id} -> {d}"))
            .ToArray();

        Assert.True(unknown.Length == 0, "Hard dependencies on modules the host does not load:\n" + string.Join('\n', unknown));
    }

    [Fact]
    public void Hard_graph_has_a_start_order()
    {
        var order = ComponentGraph.Order(ModuleHarness.All.Select(m => m.Manifest));

        Assert.Equal(ModuleHarness.All.Count, order.Count);
    }
}
