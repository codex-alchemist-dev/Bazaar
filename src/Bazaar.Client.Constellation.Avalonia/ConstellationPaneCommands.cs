using Bazaar.Contracts.Modules;

namespace Bazaar.Client.Constellation;

/// <summary>
/// The Constellation's own palette commands (doc 100 section 3.3.1): back and forward through the focus history, and zoom. Each has a
/// legal mnemonic (letters only, no <c>g</c>, <c>i</c>, <c>?</c> or <c>:</c> first, no Ctrl chord), so it shows in the palette and
/// which-key and a person can remap it. A command acts on the Constellation pane that is showing; run while none is, it waits for the
/// next one that appears, so the head can bring the pane into view and the command still lands.
/// </summary>
public static class ConstellationPaneCommands
{
    /// <summary>Back to the previous focus.</summary>
    public const string BackCommandId = "constellation.back";

    /// <summary>Forward again after <see cref="BackCommandId"/>.</summary>
    public const string ForwardCommandId = "constellation.forward";

    /// <summary>Zoom in one step (the same as <c>+</c>).</summary>
    public const string ZoomInCommandId = "constellation.zoom-in";

    /// <summary>Zoom out one step (the same as <c>-</c>).</summary>
    public const string ZoomOutCommandId = "constellation.zoom-out";

    private static readonly Dictionary<string, ConstellationCommandKind> _kinds = new(StringComparer.Ordinal)
    {
        [BackCommandId] = ConstellationCommandKind.Back,
        [ForwardCommandId] = ConstellationCommandKind.Forward,
        [ZoomInCommandId] = ConstellationCommandKind.ZoomIn,
        [ZoomOutCommandId] = ConstellationCommandKind.ZoomOut,
    };

    private static readonly List<WeakReference<ConstellationPaneView>> _attached = [];
    private static string? _pending;

    /// <summary>The commands with their titles and default mnemonics.</summary>
    public static IReadOnlyList<ClientCommandContribution> Commands { get; } =
    [
        new(BackCommandId, "Constellation: back to the previous focus", "starback"),
        new(ForwardCommandId, "Constellation: forward to the next focus", "starforward"),
        new(ZoomInCommandId, "Constellation: zoom in", "starzoomin"),
        new(ZoomOutCommandId, "Constellation: zoom out", "starzoomout"),
    ];

    /// <summary>True when <paramref name="commandId"/> is one of <see cref="Commands"/>.</summary>
    public static bool Owns(string commandId) => commandId is not null && _kinds.ContainsKey(commandId);

    /// <summary>
    /// Runs the command on the Constellation pane showing now (the one attached last). Returns true when it ran; with no pane showing
    /// it is kept and runs on the next pane that attaches, and the call returns false.
    /// </summary>
    public static bool TryRun(string commandId)
    {
        if (commandId is null || !_kinds.TryGetValue(commandId, out var kind))
        {
            return false;
        }

        if (Current() is { } view)
        {
            _pending = null;
            return view.Run(kind);
        }

        _pending = commandId;
        return false;
    }

    /// <summary>The Constellation pane showing now, or null.</summary>
    public static ConstellationPaneView? Current()
    {
        lock (_attached)
        {
            _attached.RemoveAll(reference => !reference.TryGetTarget(out _));
            return _attached.Count > 0 && _attached[^1].TryGetTarget(out var view) ? view : null;
        }
    }

    internal static void Attach(ConstellationPaneView view)
    {
        lock (_attached)
        {
            _attached.RemoveAll(reference => !reference.TryGetTarget(out var existing) || ReferenceEquals(existing, view));
            _attached.Add(new WeakReference<ConstellationPaneView>(view));
        }

        if (_pending is { } pending && _kinds.TryGetValue(pending, out var kind))
        {
            _pending = null;
            view.Run(kind);
        }
    }

    internal static void Detach(ConstellationPaneView view)
    {
        lock (_attached)
        {
            _attached.RemoveAll(reference => !reference.TryGetTarget(out var existing) || ReferenceEquals(existing, view));
        }
    }
}
