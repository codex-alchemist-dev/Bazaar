using Bazaar.Server.Constellation.Layout;
using Bazaar.Server.GitSolarSystem.Abstractions;

namespace Bazaar.Server.GitSolarSystem;

/// <summary>
/// The real <see cref="IGitSolarLayout"/>: it hands the graph to the Constellation's deterministic orbit layout
/// (<see cref="IConstellationOrbitLayout"/>, doc 19), so the solar system and the knowledge graph share one layout.
/// </summary>
public sealed class OrbitLayoutAdapter(IConstellationOrbitLayout orbit) : IGitSolarLayout
{
    /// <inheritdoc />
    public float[] Layout(int nodeCount, IReadOnlyList<(int From, int To)> edges, int coreIndex, GitSolarLayoutOptions options)
    {
        ArgumentNullException.ThrowIfNull(edges);
        ArgumentNullException.ThrowIfNull(options);

        var ids = Enumerable.Range(0, nodeCount).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        var graph = new LayoutGraph(ids, edges.Select(e => new LayoutEdge(e.From, e.To)).ToArray());
        var mapped = new OrbitLayoutOptions
        {
            Seed = options.Seed,
            OrbitSpacing = options.OrbitSpacing,
            OrbitRadiusMode = options.OrbitRadiusMode == GitSolarOrbitRadiusMode.Equal ? OrbitRadiusMode.Equal : OrbitRadiusMode.Age,
            MinOrbitRadius = options.MinOrbitRadius,
            MaxOrbitRadius = options.MaxOrbitRadius,
        };
        return orbit.Layout(graph, coreIndex, mapped, options.ActivityAges);
    }
}
