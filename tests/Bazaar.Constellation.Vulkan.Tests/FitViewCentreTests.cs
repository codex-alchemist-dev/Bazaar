namespace Bazaar.Constellation.Vulkan.Tests;

/// <summary>The fallback fit centres the nodes' bounding box on the surface, so a layout away from the origin is not in a corner.</summary>
public class FitViewCentreTests
{
    [Fact]
    public void The_bounding_box_centre_maps_to_the_centre_of_the_surface()
    {
        // Nodes between x 10..14 and y -3..1: the centre is (12, -1).
        float[] positions = [10f, -3f, 14f, 1f];

        NodeView view = VulkanConstellationRenderer.FitViewFor(positions, 2, 400, 400);

        Assert.Equal(12f, view.OffsetX, 5);
        Assert.Equal(-1f, view.OffsetY, 5);
        // The centre point lands at clip (0, 0).
        Assert.Equal(0f, (12f - view.OffsetX) * view.ScaleX, 5);
        Assert.Equal(0f, (-1f - view.OffsetY) * view.ScaleY, 5);
    }

    [Fact]
    public void The_furthest_node_sits_at_ninety_percent_of_the_half_window()
    {
        float[] positions = [10f, -3f, 14f, 1f];

        NodeView view = VulkanConstellationRenderer.FitViewFor(positions, 2, 400, 400);

        // Furthest distance from the centre is 2 (x 14 - 12); it must map to 0.9 in clip space.
        Assert.Equal(0.9f, MathF.Abs((14f - view.OffsetX) * view.ScaleX), 5);
    }

    [Fact]
    public void An_empty_layout_gives_the_identity_view()
    {
        Assert.Equal(NodeView.Identity, VulkanConstellationRenderer.FitViewFor([], 2, 400, 400));
    }
}
