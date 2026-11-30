using System.Collections.Concurrent;

namespace Bazaar.Degradation;

/// <summary>Remembers the parts that fell back to "unavailable" at run time. Thread safe. One entry per module and part.</summary>
public sealed class DegradedPartsRegistry : IDegradedParts
{
    private readonly ConcurrentDictionary<(string Module, string Part), DegradedPart> _parts = new();

    /// <inheritdoc />
    public void Report(string moduleId, string part, IReadOnlyList<string> missing)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        ArgumentException.ThrowIfNullOrWhiteSpace(part);
        ArgumentNullException.ThrowIfNull(missing);
        _parts[(moduleId, part)] = new DegradedPart(moduleId, part, missing);
    }

    /// <inheritdoc />
    public IReadOnlyList<DegradedPart> Snapshot() =>
        [.. _parts.Values.OrderBy(p => p.Module, StringComparer.Ordinal).ThenBy(p => p.Part, StringComparer.Ordinal)];
}
