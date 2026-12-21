using Avalonia.Controls;
using Bazaar.Client.Motion.Avalonia;
using ISelectable = Bazaar.Client.Focus.ISelectable;

namespace Bazaar.Client.Dashboard;

/// <summary>
/// The decision queue as a keyboard list for the panes region (doc 100 section 3.3): <c>j</c>/<c>k</c> move the selection, the
/// selected row takes the list-row selection (fill and accent bar) and scrolls into view, and <c>Enter</c> opens the selected item
/// through <see cref="DashboardPaneViewModel.Open"/>. The head registers it with its region map while the dashboard tab is active.
/// Nothing is selected until a key selects a row (doc 27: nothing focused by default).
/// </summary>
public sealed class QueueSelection : ISelectable
{
    private readonly DashboardPaneViewModel _dashboard;
    private IReadOnlyList<(WaitingItem Item, ListRow Row)> _rows = [];
    private int _selected = -1;

    internal QueueSelection(DashboardPaneViewModel dashboard) => _dashboard = dashboard;

    /// <inheritdoc />
    public int Count => _rows.Count;

    /// <inheritdoc />
    public int Selected => _selected;

    /// <summary>The selected item, or null when nothing is selected.</summary>
    public WaitingItem? SelectedItem => _selected >= 0 ? _rows[_selected].Item : null;

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public void Select(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
        Apply(index);
        _rows[index].Row.BringIntoView();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public void Activate()
    {
        if (SelectedItem is { } item) _dashboard.Open(item);
    }

    /// <summary>Clears the selection (the head calls it when the region is cleared).</summary>
    public void Clear()
    {
        if (_selected < 0) return;
        Apply(-1);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // The view rebuilt its rows (the figures moved): keep the selection on the same item, found by what it is about (a count's
    // number may have changed), or on the same index when that item is gone.
    internal void Reset(IReadOnlyList<(WaitingItem Item, ListRow Row)> rows)
    {
        var before = SelectedItem;
        _rows = rows;
        var same = before is null ? -1 : IndexOf(rows, before);
        var keep = same >= 0 ? same : _selected < rows.Count ? _selected : rows.Count - 1;
        _selected = -1;
        Apply(keep);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static int IndexOf(IReadOnlyList<(WaitingItem Item, ListRow Row)> rows, WaitingItem item)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            var other = rows[i].Item;
            if (other.Kind == item.Kind && other.Actor == item.Actor && other.Subject == item.Subject && other.IsCount == item.IsCount) return i;
        }

        return -1;
    }

    private void Apply(int index)
    {
        _selected = index;
        for (var i = 0; i < _rows.Count; i++) ThemeVisuals.SetSelected(_rows[i].Row, i == index);
    }
}
