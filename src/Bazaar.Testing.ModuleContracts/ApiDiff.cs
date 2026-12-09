namespace Bazaar.Testing.ModuleContracts;

/// <summary>The change between two snapshots. A signature change shows as one removal and one addition.</summary>
/// <param name="Removed">Members in the previous snapshot and absent from the current one.</param>
/// <param name="Added">Members new in the current snapshot.</param>
/// <param name="NewlyDeprecated">Members present in both and deprecated only in the current snapshot.</param>
public sealed record ApiDiffResult(
    IReadOnlyList<ApiMember> Removed,
    IReadOnlyList<ApiMember> Added,
    IReadOnlyList<ApiMember> NewlyDeprecated)
{
    public bool IsEmpty => Removed.Count == 0 && Added.Count == 0 && NewlyDeprecated.Count == 0;
}

/// <summary>Computes the member-level difference between two API snapshots. Pure.</summary>
public static class ApiDiff
{
    public static ApiDiffResult Compare(ApiSnapshot previous, ApiSnapshot current)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);

        var before = previous.Members.ToDictionary(m => m.Signature, StringComparer.Ordinal);
        var after = current.Members.ToDictionary(m => m.Signature, StringComparer.Ordinal);

        var removed = previous.Members.Where(m => !after.ContainsKey(m.Signature)).ToList();
        var added = current.Members.Where(m => !before.ContainsKey(m.Signature)).ToList();
        var newlyDeprecated = current.Members
            .Where(m => m.Deprecated && before.TryGetValue(m.Signature, out var old) && !old.Deprecated)
            .ToList();

        return new ApiDiffResult(removed, added, newlyDeprecated);
    }
}
