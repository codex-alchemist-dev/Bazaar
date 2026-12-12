namespace Bazaar.RyuseiFuda.PeerReview;

/// <summary>What one pass did, for the log and the tests.</summary>
public sealed record PeerReviewPassResult(int Requested, int WithoutReviewer, int Tracked, int ReAsked = 0, int Reassigned = 0);

/// <summary>
/// The peer review pass (docs/design/12, "Peer review of cards in Review" [PROPOSED]). For each card in Review it asks a reviewer by posting a
/// message in the card's GC. The record is the GC message (its key names card and version). The pass remembers in memory which keys it posted and when,
/// so it does not ask again every interval, and re-asks a silent reviewer, then gives the card to another one, all as visible messages in the same GC.
/// </summary>
public sealed class PeerReviewPass(IPeerReviewWorld world, PeerReviewOptions options, TimeProvider? clock = null) : IDisposable
{
    private sealed class Ask(ReviewerCandidate reviewer, DateTimeOffset at)
    {
        public List<ReviewerCandidate> Reviewers { get; } = [reviewer];

        public ReviewerCandidate Current => Reviewers[^1];

        public DateTimeOffset LastAt { get; set; } = at;

        public int Reminders { get; set; }
    }

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, Ask> _asked = new(StringComparer.Ordinal);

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
            foreach (var stale in _asked.Keys.Where(k => !live.Contains(k)).ToList())
            {
                _asked.Remove(stale);
            }

            int requested = 0, none = 0, reasked = 0, reassigned = 0;
            var now = _clock.GetUtcNow();
            foreach (var card in cards.OrderBy(c => c.TaskId))
            {
                var key = PeerReviewKey.Build(card.TaskId, card.Version);
                if (_asked.TryGetValue(key, out var ask))
                {
                    if (options.ReAskAfter <= TimeSpan.Zero || now - ask.LastAt < options.ReAskAfter || requested + reasked + reassigned >= options.MaxRequestsPerPass)
                    {
                        continue;
                    }

                    if (ask.Reminders < options.MaxReAsks)
                    {
                        var n = ask.Reminders + 1;
                        if (await world.PostFollowUpAsync(card, ask.Current, PeerReviewKey.Reminder(card.TaskId, card.Version, ask.Reviewers.Count - 1, n), n, null, ct).ConfigureAwait(false))
                        {
                            ask.Reminders = n;
                            ask.LastAt = now;
                            reasked++;
                        }

                        continue;
                    }

                    // The reviewer stayed silent through every reminder: hand the card to someone who has not been asked, if there is one.
                    var asked = ask.Reviewers.Select(r => r.AgentId).ToHashSet();
                    var others = await world.ReviewersAsync(card, options.ReviewerRoles, options.AddReviewerToChat, ct).ConfigureAwait(false);
                    if (ReviewerChoice.Pick(others.Where(c => !asked.Contains(c.AgentId))) is { } next
                        && await world.PostFollowUpAsync(card, next, PeerReviewKey.Reassigned(card.TaskId, card.Version, ask.Reviewers.Count), 0, ask.Current.Name, ct).ConfigureAwait(false))
                    {
                        ask.Reviewers.Add(next);
                        ask.Reminders = 0;
                        ask.LastAt = now;
                        reassigned++;
                    }

                    continue;
                }

                if (requested + reasked + reassigned >= options.MaxRequestsPerPass)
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
                    _asked[key] = new Ask(reviewer, now);
                    requested++;
                }
            }

            return new PeerReviewPassResult(requested, none, _asked.Count, reasked, reassigned);
        }
        finally
        {
            _gate.Release();
        }
    }
}
