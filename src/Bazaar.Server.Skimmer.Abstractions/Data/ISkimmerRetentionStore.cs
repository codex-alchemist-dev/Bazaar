namespace Bazaar.Server.Skimmer.Data;

/// <summary>
/// Bounded deletes of the Skimmer's derived measurement rows (doc 13, "Retention" [PROPOSED]). Only <c>gate_labels</c> and
/// <c>wake_decisions</c> are touched, never the GC log. The Postgres provider implements it.
/// </summary>
public interface ISkimmerRetentionStore
{
    /// <summary>
    /// Deletes up to <paramref name="batchSize"/> labels that are older than <paramref name="cutoff"/> and sit on a decision that is
    /// also older than <paramref name="cutoff"/>, so a label on a recent decision stays. Returns how many rows were deleted.
    /// </summary>
    Task<int> PruneLabelsAsync(DateTimeOffset cutoff, int batchSize, CancellationToken ct);

    /// <summary>
    /// Deletes up to <paramref name="batchSize"/> decisions older than <paramref name="cutoff"/> that carry no label. A decision that
    /// still has a label is kept. Returns how many rows were deleted.
    /// </summary>
    Task<int> PruneDecisionsAsync(DateTimeOffset cutoff, int batchSize, CancellationToken ct);
}
