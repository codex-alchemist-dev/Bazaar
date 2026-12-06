using Bazaar.Server.Twin.Prose;

namespace Bazaar.Server.Twin;

/// <summary>
/// Feeds the prose step (<see cref="ITwinFactSource"/>, doc 25 WP4) from the Twin fact index. Only active facts go to the reader:
/// a stale or superseded fact is not written into new prose. The step applies the trust filter itself.
/// </summary>
public sealed class StoreTwinFactSource(ITwinFactStore store) : ITwinFactSource
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<TwinFactRecord>> ReadFactsAsync(string project, CancellationToken ct)
    {
        var facts = await store.ListAsync(project, ct).ConfigureAwait(false);
        return facts
            .Where(f => f.State == TwinFactState.Active)
            .Select(f => new TwinFactRecord(f.FactId, f.ProjectId, f.Kind, f.Subject, f.Value, f.Trust, f.OriginKind, f.SourceRefs))
            .ToArray();
    }
}
