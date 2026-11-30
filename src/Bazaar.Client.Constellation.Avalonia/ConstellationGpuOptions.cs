using Avalonia.Controls;
using Cdax.Constellation.Renderer;
using Cdax.Constellation.Renderer.Core;

namespace Bazaar.Client.Constellation;

/// <summary>A native child window the GPU backend can draw into. The head's host control implements it.</summary>
public interface IConstellationNativeSurface
{
    /// <summary>The kind of native window, which tells the backend how to read the handles.</summary>
    RenderSurfaceKind Kind { get; }

    /// <summary>The display or module handle (HINSTANCE, Display*, wl_display*), or 0 where the platform has none.</summary>
    nint Display { get; }

    /// <summary>The window handle, or 0 until the native window exists.</summary>
    nint Window { get; }

    /// <summary>Raised once the native window exists and <see cref="Window"/> is valid.</summary>
    event EventHandler? WindowCreated;
}

/// <summary>
/// What a head hands the Constellation pane so the GPU path (Vulkan, doc 19) can draw: a renderer factory (a renderer attaches to
/// one window, so each view gets its own) and a native host factory. The pane keeps Skia when either is missing or refuses.
/// </summary>
/// <param name="CreateRenderer">Makes a fresh renderer for one view. The view owns and disposes it.</param>
/// <param name="CreateHost">Makes the native host control; it must implement <see cref="IConstellationNativeSurface"/>.</param>
/// <param name="UserPrefersSkia">True when the user or operator asked for the Skia path.</param>
public sealed record ConstellationGpuOptions(
    Func<IConstellationRenderer> CreateRenderer,
    Func<NativeControlHost> CreateHost,
    bool UserPrefersSkia = false);
