namespace Bazaar.Client.GitGui.Diff;

/// <summary>Which diff implementation draws a diff.</summary>
public enum DiffSurfaceKind
{
    /// <summary>The Avalonia text diff in the GitGui Avalonia module. Works on every head, including Android.</summary>
    Native,

    /// <summary>Monaco's diff editor, supplied by the Athanor module once spike S12 passes (doc 41 4.15).</summary>
    Monaco,
}

/// <summary>
/// The seam between the Git panes and whatever draws a diff (doc 52, Client). Neutral: <see cref="Create"/> returns the
/// head's control as an opaque object, the same way pane views are built (see PaneRegistry).
/// </summary>
public interface IDiffSurface
{
    DiffSurfaceKind Kind { get; }

    /// <summary>Builds the head's control for one file's diff.</summary>
    object Create(DiffModel model);
}

/// <summary>
/// Holds the diff surfaces a head registered. The native surface comes from the Avalonia module, so a head that has none
/// gets null from <see cref="Resolve"/> and the Avalonia view falls back to its own native surface.
/// </summary>
public sealed class DiffSurfaceRegistry
{
    private readonly Dictionary<DiffSurfaceKind, IDiffSurface> _surfaces = [];

    /// <summary>Adds or replaces the surface for its kind.</summary>
    public void Register(IDiffSurface surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
        _surfaces[surface.Kind] = surface;
    }

    /// <summary>The surface for <paramref name="kind"/>, or the native one when only that is registered, or null when none fits.</summary>
    public IDiffSurface? Resolve(DiffSurfaceKind kind = DiffSurfaceKind.Native) =>
        _surfaces.TryGetValue(kind, out var surface)
            ? surface
            : _surfaces.TryGetValue(DiffSurfaceKind.Native, out var native) ? native : null;
}
