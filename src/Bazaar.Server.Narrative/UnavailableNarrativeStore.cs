using System.Runtime.CompilerServices;
using Bazaar.Degradation;

namespace Bazaar.Server.Narrative;

/// <summary>
/// <see cref="INarrativeStore"/> for a host with no database (owner, 2026-12-06: no in-memory fallback). Nothing is kept: an append
/// throws <see cref="PartUnavailableException"/> (the queued sink counts it as failed) and a read yields no lines.
/// </summary>
public sealed class UnavailableNarrativeStore(DegradedPart part) : INarrativeStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public ValueTask AppendAsync(NarrativeEvent evt, CancellationToken ct) => ValueTask.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public async IAsyncEnumerable<NarrativeEvent> ReadAsync(string subjectKind, string subjectId, [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        yield break;
    }
}
