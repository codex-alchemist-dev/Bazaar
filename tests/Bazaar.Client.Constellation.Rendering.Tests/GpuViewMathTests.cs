namespace Bazaar.Constellation.Rendering.Tests;

public class GpuViewMathTests
{
    [Fact]
    public void The_fit_scale_frames_the_extent_in_the_fit_fraction_of_the_smaller_side()
    {
        // Extent 2 on a 400 x 300 surface: 0.45 * 300 / 2 = 67.5 pixels per unit, so the extent covers 135 pixels.
        Assert.Equal(67.5, GpuViewMath.FitScale(2, 400, 300), 9);
    }

    [Fact]
    public void A_zero_extent_gives_a_finite_scale()
    {
        Assert.True(double.IsFinite(GpuViewMath.FitScale(0, 400, 300)));
        Assert.True(GpuViewMath.FitScale(0, 400, 300) > 0);
    }

    [Fact]
    public void A_scaled_point_maps_back_to_its_layout_coordinate()
    {
        double scale = GpuViewMath.FitScale(0.5, 800, 600);
        float layoutX = 0.31f;
        float layoutY = -0.12f;

        (float x, float y) = GpuViewMath.ToLayout((float)(layoutX * scale), (float)(layoutY * scale), scale);

        Assert.Equal(layoutX, x, 5);
        Assert.Equal(layoutY, y, 5);
    }
}
