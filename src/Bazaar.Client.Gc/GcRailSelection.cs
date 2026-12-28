using Bazaar.Client.Focus;

namespace Bazaar.Client.Gc;

/// <summary>
/// The rail's keyboard selection (doc 100 sections 3.3 and 3.5): the region map registers it for <see cref="FocusRegion.Rail"/>, so
/// <c>j</c>/<c>k</c>, <c>gg</c>/<c>G</c> move it over <see cref="GcListViewModel.Rows"/> (pinned, then direct messages, then groups,
/// as the rail shows them), <c>Enter</c> opens the selected chat, and <c>ngc1</c> or <c>3ngc</c> select a row and open it. Selecting
/// only moves the highlight; opening is <see cref="Activate"/>. The selection follows the opened chat, and keeps its chat when the rows
/// are replaced. Use it from the UI thread only.
/// </summary>
public sealed class GcRailSelection : ISelectable
{
    private readonly GcListViewModel _list;
    private int _selected = -1;

    internal GcRailSelection(GcListViewModel list) => _list = list;

    /// <inheritdoc />
    public int Count => _list.Rows.Count;

    /// <inheritdoc />
    public int Selected => _selected;

    /// <summary>The selected row, or null when nothing is selected.</summary>
    public GcListItemViewModel? SelectedRow => _selected >= 0 && _selected < _list.Rows.Count ? _list.Rows[_selected] : null;

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public void Select(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
        if (index == _selected) return;
        _selected = index;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Opens the selected chat. Does nothing when nothing is selected, when that chat is already open (opening it again would drop and
    /// restart its connection), or when it could not be opened.
    /// </summary>
    public void Activate()
    {
        if (SelectedRow is { } row && !(row.GcId == _list.CurrentGcId && _list.CurrentChat is not null))
        {
            _list.Choose(row.GcId);
        }
    }

    /// <summary>The index of <paramref name="gcId"/> in the rows, or -1.</summary>
    public int IndexOf(Guid gcId)
    {
        var rows = _list.Rows;
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].GcId == gcId) return i;
        }

        return -1;
    }

    // The opened chat changed: select its row when it has one, and leave the selection alone otherwise.
    internal void FollowOpen()
    {
        if (_list.CurrentGcId is { } open && IndexOf(open) is >= 0 and var index)
        {
            Select(index);
        }
    }

    // The rows were replaced: keep the selected chat if it is still listed, else the opened chat's row, else nothing. Silent, so the
    // list can announce the new rows first; RaiseChanged follows.
    internal void RowsReplaced(Guid? previous)
    {
        var index = previous is { } kept ? IndexOf(kept) : -1;
        if (index < 0 && _list.CurrentGcId is { } open) index = IndexOf(open);
        _selected = index;
    }

    // The count changed with the rows, so listeners hear about it even when the index did not move.
    internal void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
}
