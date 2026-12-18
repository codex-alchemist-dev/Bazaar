using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;

namespace Bazaar.Client.Focus.Avalonia;

/// <summary>
/// The panes region's selectable (doc 100 section 3.3): it follows whichever pane is showing under a root, such as the tab body of
/// the shell's panes column, and forwards to the first visible <see cref="ISelectableHost"/> it finds there. A tab switch needs no
/// re-registration: each call looks the pane up again, and <see cref="Changed"/> follows the pane it last found. With no such pane
/// the region is empty (count 0, nothing selected). A pane key (<see cref="ISelectableKeys"/>) goes to the showing pane the same way.
/// </summary>
public sealed class PaneSelectable : ISelectable, ISelectableKeys
{
    private readonly Func<Control?> _root;
    private ISelectable? _current;

    /// <summary>Follows the panes under the control <paramref name="root"/> returns (it may return null before the shell is built).</summary>
    public PaneSelectable(Func<Control?> root)
    {
        ArgumentNullException.ThrowIfNull(root);
        _root = root;
    }

    /// <summary>Follows the panes under <paramref name="root"/>.</summary>
    public PaneSelectable(Control root)
        : this(() => root)
    {
        ArgumentNullException.ThrowIfNull(root);
    }

    /// <inheritdoc />
    public int Count => Resolve()?.Count ?? 0;

    /// <inheritdoc />
    public int Selected => Resolve()?.Selected ?? -1;

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <summary>The selectable of the pane showing now, or null when no visible pane has one.</summary>
    public ISelectable? Current => Resolve();

    /// <inheritdoc />
    public void Select(int index) => Resolve()?.Select(index);

    /// <inheritdoc />
    public void Activate() => Resolve()?.Activate();

    /// <summary>Offers <paramref name="key"/> to the showing pane's selectable when it takes keys of its own (<see cref="ISelectableKeys"/>).</summary>
    public bool TryHandleKey(char key) => Resolve() is ISelectableKeys keys && keys.TryHandleKey(key);

    /// <summary>
    /// Looks the showing pane up again now and raises <see cref="Changed"/> if it is a different one; a head calls this after a tab
    /// switch so the focus ring moves at once rather than at the next key.
    /// </summary>
    public void Refresh() => Resolve();

    private ISelectable? Resolve()
    {
        var found = Find(_root());
        if (!ReferenceEquals(found, _current))
        {
            if (_current is not null) _current.Changed -= OnCurrentChanged;
            _current = found;
            if (_current is not null) _current.Changed += OnCurrentChanged;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return _current;
    }

    // The root itself first, then its logical descendants in tree order; a hidden host (a collapsed pane) does not count.
    private static ISelectable? Find(Control? root)
    {
        if (root is null) return null;
        if (root is ISelectableHost { Selection: { } own } && root.IsVisible) return own;
        foreach (var node in root.GetLogicalDescendants())
        {
            if (node is ISelectableHost { Selection: { } selection } host && host is Visual visual && IsShown(visual, root))
            {
                return selection;
            }
        }

        return null;
    }

    // Visible on every logical step up to the root (IsEffectivelyVisible also needs the tree to be attached, which tests may not be).
    private static bool IsShown(Visual visual, Control root)
    {
        for (ILogical? node = visual; node is not null && !ReferenceEquals(node, root); node = node.LogicalParent)
        {
            if (node is Visual { IsVisible: false }) return false;
        }

        return true;
    }

    private void OnCurrentChanged(object? sender, EventArgs e) => Changed?.Invoke(this, e);
}
