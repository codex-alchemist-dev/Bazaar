namespace Bazaar.RyuseiFuda.PeerReview;

/// <summary>What one pass did, for the log and the tests.</summary>
public sealed record PeerReviewPassResult(int Requested, int WithoutReviewer, int Tracked);

/// <summary>
/// The peer review pass (docs/design/12, "Peer review of cards in Review" [PROPOSED]). For each card in Review it asks a reviewer by posting a
/// message in the card's GC. The record is the GC message (its key names card and version); the pass only remembers in memory which
/// keys it already posted, so it does not ask the GC again every interval.
/// </summary>
public sealed class PeerReviewPass(IPeerReviewWorld world, PeerReviewOptions options) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<string> _asked = [];

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    /// <summary>Runs one pass.</summary>
    public async Task<PeerReviewPassResult> RunAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var cards = await world.ReadReviewCardsAsync(options.ProjectIds, ct).ConfigureAwait(false);

            // A card that left Review, or came back at a new version, no longer needs its old key remembered.
            var live = cards.Select(c => PeerReviewKey.Build(c.TaskId, c.Version)).ToHashSet(StringComparer.Ordinal);
            _asked.RemoveWhere(k => !live.Contains(k));

            int requested = 0, none = 0;
            foreach (var card in cards.OrderBy(c => c.TaskId))
            {
                var key = PeerReviewKey.Build(card.TaskId, card.Version);
                if (_asked.Contains(key))
                {
                    continue;
                }

                if (requested >= options.MaxRequestsPerPass)
                {
                    break;
                }

                var reviewer = ReviewerChoice.Pick(await world.ReviewersAsync(card, options.ReviewerRoles, options.AddReviewerToChat, ct).ConfigureAwait(false));
                if (reviewer is null)
                {
                    none++;
                    continue;
                }

                if (await world.PostRequestAsync(card, reviewer, key, ct).ConfigureAwait(false))
                {
                    _asked.Add(key);
                    requested++;
                }
            }

            return new PeerReviewPassResult(requested, none, _asked.Count);
        }
        finally
        {
            _gate.Release();
        }
    }
}
