namespace Bazaar.Client.Constellation;

/// <summary>Which drawing path the Constellation pane uses.</summary>
public enum ConstellationBackend
{
    /// <summary>Nothing draws the graph: no usable Vulkan device or native window. The pane shows the reason as an error (owner, 2026-12-06: no fallback).</summary>
    None,

    /// <summary>The Vulkan backend (doc constellation-scale-and-lod, section 4). Needs a usable device and a native window.</summary>
    Vulkan,
}

/// <summary>The outcome of choosing a backend, with the reason shown in the pane.</summary>
public readonly record struct ConstellationBackendChoice(ConstellationBackend Backend, string Reason);

/// <summary>
/// Chooses the Constellation drawing path from what this host can actually provide. Pure, so the choice can be
/// tested without a GPU or a window. Vulkan is the only path: with no device or no native window the result is
/// <see cref="ConstellationBackend.None"/> and a clear reason, never a fallback.
/// </summary>
public static class ConstellationBackendSelection
{
    public static ConstellationBackendChoice Choose(bool vulkanDeviceAvailable, bool hostHasNativeWindowHandle)
    {
        if (!vulkanDeviceAvailable)
        {
            return new ConstellationBackendChoice(ConstellationBackend.None, "No Vulkan device was found. Install or update the graphics driver; the Constellation has no software fallback.");
        }

        if (!hostHasNativeWindowHandle)
        {
            return new ConstellationBackendChoice(ConstellationBackend.None, "This view has no native window to draw into.");
        }

        return new ConstellationBackendChoice(ConstellationBackend.Vulkan, "A Vulkan device and a native window are available.");
    }
}
