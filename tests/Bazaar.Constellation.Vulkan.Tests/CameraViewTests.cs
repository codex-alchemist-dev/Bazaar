using Cdax.Constellation.Renderer.Core;

namespace Bazaar.Constellation.Vulkan.Tests;

/// <summary>The GPU view from a camera must match the camera's own projection, so pan and zoom show what the pane measures.</summary>
public class CameraViewTests
{
    [Fact]
    public void A_camera_view_matches_the_camera_projection_for_pan_and_zoom()
    {
        var camera = new Camera2D();
        camera.CenterOn(1.5f, -2f);
        camera.ZoomAt(0f, 0f, 400, 300, 2f);

        NodeView view = VulkanConstellationRenderer.ViewFromCamera(camera, 400, 300);

        var matrix = new float[16];
        camera.WriteProjection(matrix, 400, 300);
        foreach (var (x, y) in new[] { (3f, -2f), (-7.25f, 4f), (0f, 0f) })
        {
            float clipXFromView = (x - view.OffsetX) * view.ScaleX;
            float clipYFromView = (y - view.OffsetY) * view.ScaleY;
            float clipXFromMatrix = (matrix[0] * x) + matrix[12];
            float clipYFromMatrix = (matrix[5] * y) + matrix[13];
            Assert.Equal(clipXFromMatrix, clipXFromView, 5);
            Assert.Equal(clipYFromMatrix, clipYFromView, 5);
        }
    }

    [Fact]
    public void A_camera_centre_is_the_centre_of_the_screen()
    {
        var camera = new Camera2D();
        camera.CenterOn(4f, 9f);

        NodeView view = VulkanConstellationRenderer.ViewFromCamera(camera, 640, 480);

        Assert.Equal(4f, view.OffsetX);
        Assert.Equal(9f, view.OffsetY);
    }
}
