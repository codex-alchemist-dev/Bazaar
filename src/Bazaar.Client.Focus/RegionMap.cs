namespace Bazaar.Client.Focus;

/// <summary>
/// Which shell region has the keyboard, and the selection inside it (doc 100 sections 2, 3.3 and 3.4). The key router maps its
/// motions onto these operations; the shell draws the result. Nothing is active at start (doc 27: nothing focused by default), and
/// the first motion with no active region activates <see cref="FocusRegion.Chat"/>. Only a person's key or click moves focus: a
/// layout change (<see cref="SetVisibleRegions"/>) never does (doc 41 keyboard rule, doc 45). Use it from the UI thread only.
/// </summary>
public sealed class RegionMap
{
    private static readonly FocusRegion[] _order = [FocusRegion.Rail, FocusRegion.Chat, FocusRegion.Panes];

    private readonly Dictionary<FocusRegion, ISelectable> _selectables = [];
    private IReadOnlyList<FocusRegion> _visible = _order;

    /// <summary>The regions in logical order: rail, chat, panes.</summary>
    public static IReadOnlyList<FocusRegion> Order => _order;

    /// <summary>The region that has the keyboard, or null when none has.</summary>
    public FocusRegion? Active { get; private set; }

    /// <summary>The regions the layout shows now: all three when wide, one when compact (doc 100 section 2).</summary>
    public IReadOnlyList<FocusRegion> VisibleRegions => _visible;

    /// <summary>Raised after <see cref="Active"/> changes. In compact layout the shell listens and shows the active region's column.</summary>
    public event EventHandler? ActiveChanged;

    /// <summary>
    /// Raised by <see cref="Activate"/> with the active region, after that region's selectable has run its item. The shell decides
    /// what follows; for <see cref="FocusRegion.Rail"/> it opens the chat and moves to <see cref="FocusRegion.Chat"/> (doc 100 section 3.3).
    /// </summary>
    public event EventHandler<FocusRegion>? Activated;

    /// <summary>Gives <paramref name="region"/> its selectable, replacing any earlier one.</summary>
    public void Register(FocusRegion region, ISelectable selectable)
    {
        ArgumentNullException.ThrowIfNull(selectable);
        _selectables[region] = selectable;
    }

    /// <summary>Removes the selectable of <paramref name="region"/>. The region stays focusable; it just has nothing to select.</summary>
    public void Unregister(FocusRegion region) => _selectables.Remove(region);

    /// <summary>The selectable registered for <paramref name="region"/>, or null.</summary>
    public ISelectable? SelectableOf(FocusRegion region) => _selectables.GetValueOrDefault(region);

    /// <summary>
    /// Moves the active region <paramref name="delta"/> steps along rail, chat, panes (<c>h</c> is -1, <c>l</c> is +1, a count
    /// multiplies). Clamped at both ends, no wrap. With no active region, activates <see cref="FocusRegion.Chat"/> and ignores the delta.
    /// The walk uses the logical order in compact layout too: there it switches the visible column.
    /// </summary>
    public void MoveRegion(int delta)
    {
        if (Active is not { } current)
        {
            SetActive(FocusRegion.Chat);
            return;
        }

        var index = Math.Clamp((long)Array.IndexOf(_order, current) + delta, 0, _order.Length - 1);
        SetActive(_order[index]);
    }

    /// <summary>
    /// Moves the selection inside the active region <paramref name="delta"/> items (<c>j</c> is +1, <c>k</c> is -1), clamped to the
    /// first and last item. With nothing selected, a forward move selects the first item and a backward move the last. With no active
    /// region, activates <see cref="FocusRegion.Chat"/> and selects nothing.
    /// </summary>
    public void MoveSelection(int delta)
    {
        if (ActiveSelectable() is not { Count: > 0 } selectable || delta == 0)
        {
            return;
        }

        var last = selectable.Count - 1;
        var current = selectable.Selected;
        var target = current < 0 || current > last
            ? (delta > 0 ? 0 : last)
            : (int)Math.Clamp((long)current + delta, 0, last);
        SelectIfChanged(selectable, target);
    }

    /// <summary>Selects the first item of the active region (<c>gg</c>). With no active region, activates <see cref="FocusRegion.Chat"/>.</summary>
    public void SelectFirst()
    {
        if (ActiveSelectable() is { Count: > 0 } selectable)
        {
            SelectIfChanged(selectable, 0);
        }
    }

    /// <summary>Selects the last item of the active region (<c>G</c>). With no active region, activates <see cref="FocusRegion.Chat"/>.</summary>
    public void SelectLast()
    {
        if (ActiveSelectable() is { Count: > 0 } selectable)
        {
            SelectIfChanged(selectable, selectable.Count - 1);
        }
    }

    /// <summary>
    /// Runs the selected item of the active region (<c>Enter</c>): calls its selectable's <see cref="ISelectable.Activate"/>, then
    /// raises <see cref="Activated"/>. Does nothing with no active region, and nothing when the region's selectable has no item
    /// selected, so the shell never leaves the rail for a chat that did not open. A region with no selectable still raises
    /// <see cref="Activated"/>, for the shell to handle.
    /// </summary>
    public void Activate()
    {
        if (Active is not { } region)
        {
            return;
        }

        if (SelectableOf(region) is { } selectable)
        {
            if (selectable.Selected < 0 || selectable.Selected >= selectable.Count)
            {
                return;
            }

            selectable.Activate();
        }

        Activated?.Invoke(this, region);
    }

    /// <summary>Makes <paramref name="region"/> the active region, for a click inside it or a command such as <c>ngc1</c>.</summary>
    public void Focus(FocusRegion region) => SetActive(region);

    /// <summary>Clears the active region, back to nothing focused (<c>Esc</c> with nothing pending).</summary>
    public void Clear() => SetActive(null);

    /// <summary>
    /// Records which regions the layout shows (doc 100 section 2). Never changes <see cref="Active"/>: resizing never moves focus,
    /// even when the active region's column is hidden (doc 41). Duplicates are dropped; the logical order is kept.
    /// </summary>
    public void SetVisibleRegions(IReadOnlyList<FocusRegion> regions)
    {
        ArgumentNullException.ThrowIfNull(regions);
        _visible = [.. _order.Where(regions.Contains)];
    }

    /// <summary>True when the layout shows <paramref name="region"/>.</summary>
    public bool IsVisible(FocusRegion region) => _visible.Contains(region);

    // The active region's selectable. The first motion with no active region activates chat and selects nothing (doc 100 section 3.3).
    private ISelectable? ActiveSelectable()
    {
        if (Active is not { } region)
        {
            SetActive(FocusRegion.Chat);
            return null;
        }

        return SelectableOf(region);
    }

    private static void SelectIfChanged(ISelectable selectable, int index)
    {
        if (selectable.Selected != index)
        {
            selectable.Select(index);
        }
    }

    private void SetActive(FocusRegion? region)
    {
        if (Active == region)
        {
            return;
        }

        Active = region;
        ActiveChanged?.Invoke(this, EventArgs.Empty);
    }
}
