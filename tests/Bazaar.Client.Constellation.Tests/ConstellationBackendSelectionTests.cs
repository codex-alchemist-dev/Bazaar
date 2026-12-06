namespace Bazaar.Client.Constellation.Tests;

public class ConstellationBackendSelectionTests
{
    [Fact]
    public void Chooses_vulkan_when_a_device_and_a_native_window_exist()
    {
        ConstellationBackendChoice choice = ConstellationBackendSelection.Choose(vulkanDeviceAvailable: true, hostHasNativeWindowHandle: true);

        Assert.Equal(ConstellationBackend.Vulkan, choice.Backend);
    }

    [Fact]
    public void No_vulkan_device_is_an_error_not_a_fallback()
    {
        ConstellationBackendChoice choice = ConstellationBackendSelection.Choose(vulkanDeviceAvailable: false, hostHasNativeWindowHandle: true);

        Assert.Equal(ConstellationBackend.None, choice.Backend);
        Assert.Contains("No Vulkan device", choice.Reason);
    }

    [Fact]
    public void No_native_window_is_an_error_not_a_fallback()
    {
        ConstellationBackendChoice choice = ConstellationBackendSelection.Choose(vulkanDeviceAvailable: true, hostHasNativeWindowHandle: false);

        Assert.Equal(ConstellationBackend.None, choice.Backend);
        Assert.Contains("no native window", choice.Reason);
    }
}
