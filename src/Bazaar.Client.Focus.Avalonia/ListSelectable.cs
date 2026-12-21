using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace Bazaar.Client.Focus.Avalonia;

/// <summary>
/// Lets a <see cref="ListBox"/> take part in region focus (doc 100 section 3.3): <c>j</c>/<c>k</c> move its selection, the selected
/// row scrolls into view, and <c>Enter</c> runs the row through the callback and <see cref="Activated"/>. Register it with
/// <see cref="RegionMap.Register"/>; dispose it to unhook it from the list.
/// </summary>
public sealed class ListSelectable : ISelectable, IDisposable
{
    private readonly ListBox _list;
    private readonly Action<int>? _activate;

    /// <summary>Wraps <paramref name="list"/>. <paramref name="activate"/>, when given, runs with the selected index on <see cref="Activate"/>.</summary>
    public ListSelectable(ListBox list, Action<int>? activate = null)
    {
        ArgumentNullException.ThrowIfNull(list);
        _list = list;
        _activate = activate;
        _list.PropertyChanged += OnListPropertyChanged;
    }

    /// <inheritdoc />
    public int Count => _list.ItemCount;

    /// <inheritdoc />
    public int Selected => _list.SelectedIndex;

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <summary>Raised by <see cref="Activate"/> with the selected index, after the callback.</summary>
    public event EventHandler<int>? Activated;

    /// <inheritdoc />
    public void Select(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
        _list.SelectedIndex = index;
        _list.ScrollIntoView(index);
    }

    /// <inheritdoc />
    public void Activate()
    {
        var index = Selected;
        if (index < 0 || index >= Count) return;
        _activate?.Invoke(index);
        Activated?.Invoke(this, index);
    }

    /// <inheritdoc />
    public void Dispose() => _list.PropertyChanged -= OnListPropertyChanged;

    private void OnListPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == SelectingItemsControl.SelectedIndexProperty || e.Property == ItemsControl.ItemCountProperty)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
