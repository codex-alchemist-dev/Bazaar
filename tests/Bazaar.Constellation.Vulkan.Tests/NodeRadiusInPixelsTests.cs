namespace Bazaar.Constellation.Vulkan.Tests;

/// <summary>
/// The default node radius is given in screen pixels and converted to world units from the live view, so nodes keep their
/// size on screen whatever the layout extent.
/// </summary>
public class NodeRadiusInPixelsTests
{
    [Fact]
    public void A_pixel_is_two_over_scale_times_height_world_units()
    {
        // Clip spans two units over the height; the view scales y by 0.5 over a 400 px surface: 2 / (0.5 * 400) = 0.01.
        var view = new NodeView(0f, 0f, 0.5f, 0.5f);

        Assert.Equal(0.01f, VulkanConstellationRenderer.WorldPerPixel(view, 400), 6);
    }

    [Fact]
    public void A_zero_height_or_scale_falls_back_to_one_world_unit_per_pixel()
    {
        Assert.Equal(1f, VulkanConstellationRenderer.WorldPerPixel(new NodeView(0f, 0f, 1f, 0f), 400));
        Assert.Equal(1f, VulkanConstellationRenderer.WorldPerPixel(new NodeView(0f, 0f, 1f, 1f), 0));
    }

    [Fact]
    public void The_default_radius_is_five_pixels_in_world_units()
    {
        float worldPerPixel = VulkanConstellationRenderer.WorldPerPixel(new NodeView(0f, 0f, 0.5f, 0.5f), 400);

        Assert.Equal(0.05f, VulkanConstellationRenderer.NodeRadiusWorld(VulkanConstellationRenderer.DefaultNodeRadiusPixels, worldPerPixel), 6);
    }

    [Fact]
    public void A_larger_view_scale_gives_a_smaller_world_radius_for_the_same_pixels()
    {
        float near = VulkanConstellationRenderer.NodeRadiusWorld(5f, VulkanConstellationRenderer.WorldPerPixel(new NodeView(0f, 0f, 2f, 2f), 400));
        float far = VulkanConstellationRenderer.NodeRadiusWorld(5f, VulkanConstellationRenderer.WorldPerPixel(new NodeView(0f, 0f, 0.5f, 0.5f), 400));

        Assert.True(near < far);
    }
}
