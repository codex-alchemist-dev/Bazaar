using System.ComponentModel;
using Bazaar.Client.Focus;

namespace Bazaar.Client.Constellation;

/// <summary>One row of the keyboard list mirror: a node, whether it is the focused centre or one of its neighbours, and its spoken name.</summary>
public sealed record ConstellationMirrorRow(string NodeId, string Label, string Kind, bool IsCentre, bool IsNeighbour = false)
{
    /// <summary>The name a screen reader speaks for the row: the title, the kind, then "focused" or "linked" (doc 19, accessible list mirror).</summary>
    public string AccessibleName => IsCentre ? $"{Label}, {Kind}, focused" : IsNeighbour ? $"{Label}, {Kind}, linked" : $"{Label}, {Kind}";
}

/// <summary>
/// The Constellation's keyboard list mirror as the panes region drives it (doc 100 section 3.3.1; doc 19, question 3's default: the
/// mirror is required for v1). With a node focused the rows are that centre first, then its neighbours ordered by kind and then title,
/// then every other node in the same order, so <c>j</c> and <c>k</c> step through the neighbours first, <c>gg</c> is the centre and
/// the list stays the keyboard and screen-reader view of the whole graph (doc 36). Before any focus the rows are every node in that order. Selecting a row moves only the selection; <see cref="Activate"/>
/// focuses the selected node, which sends a <c>FocusRequest</c> so the server restructures the graph around it, and the mirror then
/// rebuilds around the new centre. Pure: no Avalonia.
/// </summary>
public sealed class ConstellationMirror : ISelectable, ISelectableKeys
{
    private readonly ConstellationPaneViewModel _pane;
    private readonly Func<ConstellationCommandKind, bool>? _zoom;
    private List<ConstellationMirrorRow> _rows = [];
    private string? _builtFor;
    private bool _built;

    /// <param name="pane">The pane whose nodes and focus the mirror follows.</param>
    /// <param name="zoom">Carries out a zoom key (<c>+</c> or <c>-</c>) on the view; null when the view cannot zoom.</param>
    public ConstellationMirror(ConstellationPaneViewModel pane, Func<ConstellationCommandKind, bool>? zoom = null)
    {
        _pane = pane ?? throw new ArgumentNullException(nameof(pane));
        _zoom = zoom;
        _pane.PropertyChanged += OnPaneChanged;
        Rebuild();
    }

    /// <summary>The rows in order.</summary>
    public IReadOnlyList<ConstellationMirrorRow> Rows => _rows;

    /// <inheritdoc />
    public int Count => _rows.Count;

    /// <inheritdoc />
    public int Selected { get; private set; } = -1;

    /// <summary>The selected row, or null.</summary>
    public ConstellationMirrorRow? SelectedRow => Selected >= 0 && Selected < _rows.Count ? _rows[Selected] : null;

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public void Select(int index)
    {
        if (index < 0 || index >= _rows.Count || index == Selected)
        {
            return;
        }

        Selected = index;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Focuses the selected node (Enter). The centre is already focused, so activating it changes nothing.</summary>
    public void Activate()
    {
        if (SelectedRow is { IsCentre: false } row)
        {
            _pane.Command(new ConstellationCommand(ConstellationCommandKind.Focus, row.NodeId));
        }
    }

    /// <summary>The pane's own non-letter keys in Normal mode: <c>+</c> and <c>-</c> zoom (doc 100 section 3.3.1).</summary>
    public bool TryHandleKey(char key)
    {
        if (char.IsLetterOrDigit(key)
            || !ConstellationKeymap.TryResolve(key.ToString(), out var kind)
            || kind is not (ConstellationCommandKind.ZoomIn or ConstellationCommandKind.ZoomOut))
        {
            return false;
        }

        if (_zoom is not null)
        {
            return _zoom(kind);
        }

        _pane.Command(new ConstellationCommand(kind));
        return true;
    }

    private void OnPaneChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ConstellationPaneViewModel.FocusedNodeId) && _pane.FocusedNodeId != _builtFor)
        {
            Rebuild();
        }
    }

    private void Rebuild()
    {
        string? centre = _pane.FocusedNodeId;
        List<ConstellationMirrorRow> rows;
        if (centre is not null && _pane.TryGetNode(centre, out var focused))
        {
            var linked = _pane.Neighbours(centre).ToHashSet(StringComparer.Ordinal);
            var neighbours = _pane.Nodes.Where(n => linked.Contains(n.Id));
            var others = _pane.Nodes.Where(n => n.Id != centre && !linked.Contains(n.Id));
            rows = [new ConstellationMirrorRow(focused.Id, focused.Label, focused.Kind, true), .. Ordered(neighbours, neighbour: true), .. Ordered(others)];
        }
        else
        {
            rows = Ordered(_pane.Nodes);
        }

        bool firstBuild = !_built;
        _built = true;
        _builtFor = centre;
        _rows = rows;
        // A new centre starts the selection on itself (gg); with nothing focused nothing is selected until j or k.
        Selected = centre is not null && rows.Count > 0 ? 0 : -1;
        if (!firstBuild)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    // Kind, then title, both ordinal; ties keep their input order (the order of the accessible node list).
    private static List<ConstellationMirrorRow> Ordered(IEnumerable<ConstellationNode> nodes, bool neighbour = false) => nodes
        .OrderBy(n => n.Kind, StringComparer.Ordinal)
        .ThenBy(n => n.Label, StringComparer.Ordinal)
        .Select(n => new ConstellationMirrorRow(n.Id, n.Label, n.Kind, false, neighbour))
        .ToList();
}
