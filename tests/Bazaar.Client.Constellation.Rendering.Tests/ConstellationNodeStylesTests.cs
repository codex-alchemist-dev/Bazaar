using Bazaar.Constellation.Rendering;
using Cdax.Constellation.Renderer;
using Cdax.Constellation.Renderer.Core;

namespace Bazaar.Constellation.Rendering.Tests;

public class ConstellationNodeStylesTests
{
    private static readonly NodeStyle _fallback = NodeStyle.Create(0.5f, 0.5f, 0.5f, 1f, 2f);

    [Fact]
    public void No_clusters_gives_the_fallback_to_every_node()
    {
        var scene = new ConstellationScene(3, ReadOnlyMemory<int>.Empty, ReadOnlyMemory<int>.Empty);
        NodeStyleTable table = ConstellationNodeStyles.Build(scene, _fallback);

        Assert.Equal(3, table.NodeCount);
        for (int node = 0; node < 3; node++)
        {
            Assert.Equal(_fallback, table.Get(node));
        }
    }

    [Fact]
    public void Each_node_gets_the_style_of_its_cluster()
    {
        int[] clusters = [0, 3, 8, 1];
        var scene = new ConstellationScene(4, ReadOnlyMemory<int>.Empty, clusters);
        NodeStyleTable table = ConstellationNodeStyles.Build(scene, _fallback);

        for (int node = 0; node < clusters.Length; node++)
        {
            Assert.Equal(ConstellationNodeStyles.ForCluster(clusters[node]), table.Get(node));
        }
    }

    [Fact]
    public void Equal_cluster_ids_get_equal_styles()
    {
        int[] clusters = [5, 2, 5, 2];
        var scene = new ConstellationScene(4, ReadOnlyMemory<int>.Empty, clusters);
        NodeStyleTable table = ConstellationNodeStyles.Build(scene, _fallback);

        Assert.Equal(table.Get(0), table.Get(2));
        Assert.Equal(table.Get(1), table.Get(3));
    }

    [Fact]
    public void Cluster_ids_one_palette_length_apart_share_a_style()
    {
        int count = ConstellationNodeStyles.Palette.Count;
        Assert.Equal(ConstellationNodeStyles.ForCluster(1), ConstellationNodeStyles.ForCluster(1 + count));
    }

    [Fact]
    public void Negative_cluster_id_maps_into_the_palette()
    {
        int count = ConstellationNodeStyles.Palette.Count;
        NodeStyle style = ConstellationNodeStyles.ForCluster(-1);

        Assert.Contains(style, ConstellationNodeStyles.Palette);
        Assert.Equal(ConstellationNodeStyles.Palette[count - 1], style);
        Assert.Equal(ConstellationNodeStyles.Palette[0], ConstellationNodeStyles.ForCluster(-count));
    }

    [Fact]
    public void Every_palette_entry_passes_validation()
    {
        Assert.True(ConstellationNodeStyles.Palette.Count >= 8);
        foreach (NodeStyle style in ConstellationNodeStyles.Palette)
        {
            NodeStyle checkedStyle = NodeStyle.Create(style.Red, style.Green, style.Blue, style.Alpha, style.Radius);
            Assert.Equal(style, checkedStyle);
        }
    }

    [Fact]
    public void Zero_node_scene_gives_an_empty_table()
    {
        var scene = new ConstellationScene(0, ReadOnlyMemory<int>.Empty, ReadOnlyMemory<int>.Empty);
        NodeStyleTable table = ConstellationNodeStyles.Build(scene, _fallback);

        Assert.Equal(0, table.NodeCount);
    }

    [Fact]
    public void Null_scene_throws()
    {
        Assert.Throws<ArgumentNullException>(() => ConstellationNodeStyles.Build(null!, _fallback));
    }

    [Fact]
    public void BuildColoured_keeps_cluster_colours_and_takes_size_from_the_fallback()
    {
        int[] clusters = [0, 1];
        var scene = new ConstellationScene(2, ReadOnlyMemory<int>.Empty, clusters);
        NodeStyle fallback = NodeStyle.Create(0.5f, 0.5f, 0.5f, 1f, 0.02f, 0.3f);
        NodeStyleTable table = ConstellationNodeStyles.BuildColoured(scene, fallback);

        for (int node = 0; node < 2; node++)
        {
            NodeStyle expected = ConstellationNodeStyles.ForCluster(clusters[node]);
            NodeStyle actual = table.Get(node);
            Assert.Equal((expected.Red, expected.Green, expected.Blue, expected.Alpha), (actual.Red, actual.Green, actual.Blue, actual.Alpha));
            Assert.Equal(0.02f, actual.Radius);
            Assert.Equal(0.3f, actual.RingWidth);
        }
    }

    [Fact]
    public void BuildColoured_without_clusters_gives_the_fallback()
    {
        var scene = new ConstellationScene(2, ReadOnlyMemory<int>.Empty, ReadOnlyMemory<int>.Empty);
        Assert.Equal(_fallback, ConstellationNodeStyles.BuildColoured(scene, _fallback).Get(1));
    }
}
