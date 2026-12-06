using Bazaar.Constellation.Rendering;
using Vortice.Vulkan;

namespace Bazaar.Constellation.Vulkan.Tests;

/// <summary>
/// The overlay pass reads the canvas bytes through its vertex layout. These checks pin the layout to the canvas packing
/// (position at offset 0, colour at <see cref="OverlayCanvas.ColourOffset"/>, stride <see cref="OverlayCanvas.VertexStride"/>)
/// without needing a GPU.
/// </summary>
public class OverlayPassLayoutTests
{
    [Fact]
    public void The_binding_stride_is_the_canvas_vertex_stride()
    {
        VkVertexInputBindingDescription[] bindings = OverlayPass.Bindings;

        Assert.Single(bindings);
        Assert.Equal((uint)OverlayCanvas.VertexStride, bindings[0].stride);
        Assert.Equal(VkVertexInputRate.Vertex, bindings[0].inputRate);
    }

    [Fact]
    public void Position_is_read_from_offset_zero_and_colour_from_the_canvas_colour_offset()
    {
        VkVertexInputAttributeDescription[] attributes = OverlayPass.Attributes;

        Assert.Equal(2, attributes.Length);
        Assert.Equal(0u, attributes[0].location);
        Assert.Equal(VkFormat.R32G32B32Sfloat, attributes[0].format);
        Assert.Equal(0u, attributes[0].offset);
        Assert.Equal(1u, attributes[1].location);
        Assert.Equal(VkFormat.R32G32B32A32Sfloat, attributes[1].format);
        Assert.Equal((uint)OverlayCanvas.ColourOffset, attributes[1].offset);
    }

    [Fact]
    public void The_colour_attribute_ends_within_the_vertex()
    {
        Assert.Equal(OverlayCanvas.VertexStride, OverlayCanvas.ColourOffset + (4 * sizeof(float)));
    }
}
