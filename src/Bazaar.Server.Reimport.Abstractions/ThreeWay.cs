namespace Bazaar.Server.Reimport;

/// <summary>One field both sides changed to different values (doc 76 section 6.2). Ours stays in place until a human decides.</summary>
public sealed record FieldConflict(
    string TargetKind, string TargetId, string Field,
    string? Base, string? Ours, string? Theirs);

/// <summary>
/// The result of the pure resolver over one object. <see cref="Resolved"/> holds, for every field theirs carries, the value the
/// object has after the re-import without a human decision (ours where ours stands or is in conflict, theirs where it was applied).
/// <see cref="AppliedFields"/> names the fields whose resolved value is theirs, which are the only fields a target is asked to write.
/// </summary>
public sealed record ResolutionOutcome(
    IReadOnlyDictionary<string, string?> Resolved,
    IReadOnlyList<FieldConflict> Conflicts,
    IReadOnlyList<string> AppliedFields);

/// <summary>Pure per-field three-way resolver (doc 76 section 6.2). No I/O. Throws nothing for ordinary data.</summary>
public interface IThreeWayResolver
{
    /// <summary>
    /// Resolves the fields present in <paramref name="theirs"/>. A field theirs does not carry is never a request to clear it.
    /// Values are compared ordinally, and <see langword="null"/> (no value) differs from the empty string.
    /// </summary>
    ResolutionOutcome Resolve(
        IReadOnlyDictionary<string, string?> baseline,
        IReadOnlyDictionary<string, string?> ours,
        IReadOnlyDictionary<string, string?> theirs);
}

/// <summary>
/// The four-row matrix of doc 76 section 6.2. Theirs unchanged: ours stands. Theirs changed and ours unchanged: apply theirs.
/// Both changed to the same value: ours stands, no conflict. Both changed to different values: conflict, ours stays, never resolved
/// automatically. No setting softens any row: there is no last-write-wins and no rejection of a whole re-import over one field.
/// </summary>
public sealed class ThreeWayResolver : IThreeWayResolver
{
    /// <inheritdoc />
    public ResolutionOutcome Resolve(
        IReadOnlyDictionary<string, string?> baseline,
        IReadOnlyDictionary<string, string?> ours,
        IReadOnlyDictionary<string, string?> theirs) => ResolveFor(string.Empty, string.Empty, baseline, ours, theirs);

    /// <summary>Resolves one object and stamps each conflict with its target kind and id.</summary>
    public static ResolutionOutcome ResolveFor(
        string targetKind, string targetId,
        IReadOnlyDictionary<string, string?> baseline,
        IReadOnlyDictionary<string, string?> ours,
        IReadOnlyDictionary<string, string?> theirs)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(ours);
        ArgumentNullException.ThrowIfNull(theirs);

        var resolved = new Dictionary<string, string?>(theirs.Count, StringComparer.Ordinal);
        var conflicts = new List<FieldConflict>();
        var applied = new List<string>();

        foreach (var field in theirs.Keys.Order(StringComparer.Ordinal))
        {
            var t = theirs[field];
            var b = Value(baseline, field);
            var o = Value(ours, field);

            if (string.Equals(t, b, StringComparison.Ordinal))
            {
                resolved[field] = o; // stale source: ours stands
            }
            else if (string.Equals(o, b, StringComparison.Ordinal))
            {
                resolved[field] = t; // only theirs changed
                applied.Add(field);
            }
            else if (string.Equals(o, t, StringComparison.Ordinal))
            {
                resolved[field] = o; // both changed to the same value: nothing for a human to decide
            }
            else
            {
                resolved[field] = o; // genuine conflict: ours stays, a human decides
                conflicts.Add(new FieldConflict(targetKind, targetId, field, b, o, t));
            }
        }

        return new ResolutionOutcome(resolved, conflicts, applied);
    }

    private static string? Value(IReadOnlyDictionary<string, string?> map, string field) =>
        map.TryGetValue(field, out var v) ? v : null;
}
