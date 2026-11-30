namespace Bazaar.Client.DiffViewer;

/// <summary>One labelled value of a diff row, for example <c>Base</c> or <c>Theirs</c>. A null value is an absent field and is shown as such.</summary>
public sealed record DiffCell(string Label, string? Value)
{
    /// <summary>What the cell shows: the value, or the word for none. An empty string is shown as empty, not as absent.</summary>
    public string Display => Value is null ? "(absent)" : Value.Length == 0 ? "(empty)" : Value;
}

/// <summary>A per-field action. The viewer only calls <paramref name="Run"/>; it never decides anything itself.</summary>
public sealed record DiffAction(string Id, string Label, Func<Task> Run);

/// <summary>A field the person may type a value for, with the callback that receives it.</summary>
public sealed record DiffManualEntry(string Label, Func<string, Task> Apply);

/// <summary>
/// One row of the shared diff component (docs/design/76 section 7). A generic <c>{field, values}</c> row: two cells for old and new, three
/// for base, theirs and ours, or one for a cleanly resolved field. The actions are callbacks the owner of the pane supplies; the viewer
/// holds no rule and re-derives nothing.
/// </summary>
/// <param name="Id">Stable id of the row, used for control names.</param>
/// <param name="Field">The field name.</param>
/// <param name="Cells">The values, in the order they are shown.</param>
/// <param name="Actions">Per-field actions, in the order they are shown.</param>
/// <param name="Marker">A word shown on the row, for example <c>Stale</c>, or null.</param>
/// <param name="Manual">An optional typed-value entry, or null.</param>
public sealed record DiffRow(string Id, string Field, IReadOnlyList<DiffCell> Cells, IReadOnlyList<DiffAction> Actions, string? Marker = null, DiffManualEntry? Manual = null)
{
    /// <summary>A row with an old and a new value.</summary>
    public static DiffRow TwoWay(string id, string field, string? oldValue, string? newValue, IReadOnlyList<DiffAction>? actions = null) =>
        new(id, field, [new DiffCell("Old", oldValue), new DiffCell("New", newValue)], actions ?? []);

    /// <summary>A row of a three-way conflict: base, theirs and ours, in that order, which is also the order a screen reader reads them.</summary>
    public static DiffRow ThreeWay(string id, string field, string? baseValue, string? theirs, string? ours, IReadOnlyList<DiffAction>? actions = null, string? marker = null, DiffManualEntry? manual = null) =>
        new(id, field, [new DiffCell("Base", baseValue), new DiffCell("Theirs", theirs), new DiffCell("Ours", ours)], actions ?? [], marker, manual);

    /// <summary>A cleanly resolved field: one value.</summary>
    public static DiffRow Resolved(string id, string field, string? value) => new(id, field, [new DiffCell("Value", value)], []);

    /// <summary>The sentence a screen reader gets for the row: the field then each label and value.</summary>
    public string AccessibleName => $"{Field}, " + string.Join(", ", Cells.Select(c => $"{c.Label.ToLowerInvariant()} {c.Display}")) + (Marker is null ? string.Empty : $", {Marker.ToLowerInvariant()}");
}
