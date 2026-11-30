using Bazaar.Server.Host.Composition;
using Cdax.Core;

namespace Bazaar.Server.Host.Tests;

/// <summary>Every component the host composes has a unique manifest id, so no two components can shadow each other's lookups.</summary>
public sealed class HostComponentIdTests
{
    [Fact]
    public void Host_component_ids_are_unique()
    {
        var duplicates = HostComponents.All
            .GroupBy(c => c.Manifest.Id, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();

        Assert.True(duplicates.Count == 0, "Duplicate component ids: " + string.Join(", ", duplicates));
    }

    [Fact]
    public void Host_component_graph_orders_without_duplicate_ids()
    {
        var ordered = ComponentGraph.Order(HostComponents.All.Select(c => c.Manifest));

        Assert.Equal(HostComponents.All.Count, ordered.Count);
    }
}
