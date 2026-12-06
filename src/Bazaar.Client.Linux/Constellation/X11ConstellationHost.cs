using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Bazaar.Client.Constellation;
using Cdax.Constellation.Renderer.Core;

namespace Bazaar.Client.Linux.Constellation;

/// <summary>
/// The Linux (X11) host for the Constellation view: a native child window that Avalonia places in the layout, so the Vulkan
/// backend can draw into it (doc 19: Vulkan on every client). It opens its own X connection and creates the child on it; window ids
/// are server-wide, so the child parents to Avalonia's window. A Wayland session has no X parent, so the host refuses to
/// create a window and the pane shows its accessible list and the reason.
/// </summary>
public sealed partial class X11ConstellationHost : NativeControlHost, IConstellationNativeSurface
{
    private nint _display;
    private nint _child;

    /// <inheritdoc />
    public RenderSurfaceKind Kind => RenderSurfaceKind.Xlib;

    /// <inheritdoc />
    public nint Display => _display;

    /// <inheritdoc />
    public nint Window => _child;

    /// <inheritdoc />
    public event EventHandler? WindowCreated;

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        ArgumentNullException.ThrowIfNull(parent);

        // Only an XID parent can host an X child. Anything else (Wayland) falls back to the default empty handle.
        if (!string.Equals(parent.HandleDescriptor, "XID", StringComparison.Ordinal) || parent.Handle == 0)
        {
            return base.CreateNativeControlCore(parent);
        }

        try
        {
            _display = NativeMethods.XOpenDisplay(0);
            if (_display == 0)
            {
                return base.CreateNativeControlCore(parent);
            }

            _child = NativeMethods.XCreateSimpleWindow(_display, parent.Handle, 0, 0, (uint)PixelOf(Bounds.Width), (uint)PixelOf(Bounds.Height), 0, 0, 0);
            if (_child == 0)
            {
                _ = NativeMethods.XCloseDisplay(_display);
                _display = 0;
                return base.CreateNativeControlCore(parent);
            }

            _ = NativeMethods.XMapWindow(_display, _child);
            _ = NativeMethods.XFlush(_display);
        }
        catch (DllNotFoundException)
        {
            _display = 0;
            _child = 0;
            return base.CreateNativeControlCore(parent);
        }

        WindowCreated?.Invoke(this, EventArgs.Empty);
        return new PlatformHandle(_child, "XID");
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        ArgumentNullException.ThrowIfNull(control);

        if (_display != 0 && _child != 0)
        {
            _ = NativeMethods.XDestroyWindow(_display, _child);
            _ = NativeMethods.XFlush(_display);
            _ = NativeMethods.XCloseDisplay(_display);
        }
        else
        {
            base.DestroyNativeControlCore(control);
        }

        _display = 0;
        _child = 0;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var result = base.ArrangeOverride(finalSize);
        if (_display != 0 && _child != 0)
        {
            _ = NativeMethods.XResizeWindow(_display, _child, (uint)PixelOf(finalSize.Width), (uint)PixelOf(finalSize.Height));
            _ = NativeMethods.XFlush(_display);
        }

        return result;
    }

    private int PixelOf(double dip)
    {
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        return Math.Max(1, (int)(dip * scale));
    }

    internal static partial class NativeMethods
    {
        [LibraryImport("libX11.so.6")]
        internal static partial nint XOpenDisplay(nint displayName);

        [LibraryImport("libX11.so.6")]
        internal static partial int XCloseDisplay(nint display);

        [LibraryImport("libX11.so.6")]
        internal static partial nint XCreateSimpleWindow(
            nint display,
            nint parent,
            int x,
            int y,
            uint width,
            uint height,
            uint borderWidth,
            nuint border,
            nuint background);

        [LibraryImport("libX11.so.6")]
        internal static partial int XMapWindow(nint display, nint window);

        [LibraryImport("libX11.so.6")]
        internal static partial int XDestroyWindow(nint display, nint window);

        [LibraryImport("libX11.so.6")]
        internal static partial int XResizeWindow(nint display, nint window, uint width, uint height);

        [LibraryImport("libX11.so.6")]
        internal static partial int XFlush(nint display);
    }
}
