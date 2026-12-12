namespace Bazaar.RyuseiFuda.Revive;

/// <summary>What one pass did, for the log and the tests.</summary>
public sealed record RevivePassResult(int Revived, int Tracked, int Reassigned = 0);

/// <summary>
/// The resume pass (docs/design/12, "Resume of stalled In progress cards" [PROPOSED]). It re-wakes the owner of an In progress card that has
/// no queued or running wake, after an idle gap, within per-card, per-agent and per-pass caps. The ledger is in memory; a restart only delays a wake,
/// and the wake's source key is the dedupe key, so it never duplicates one. Passes are serialised.
/// </summary>
public sealed class RevivePass(IReviveWorld world, ReviveOptions options, TimeProvider time, ICardOfferExclusions? exclusions = null) : IDisposable
{
    private const int _keyRetries = 8;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<Guid, Entry> _cards = [];
    private readonly Dictionary<Guid, List<DateTimeOffset>> _byAgent = [];

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    /// <summary>Runs one pass.</summary>
    public async Task<RevivePassResult> RunAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = time.GetUtcNow();
            var cards = await world.ReadInProgressAsync(options.ProjectIds, ct).ConfigureAwait(false);

            // A card that left In progress, or lost its owner, is forgotten: the wake stops the moment the card moves.
            var live = cards.Select(c => c.TaskId).ToHashSet();
            foreach (var gone in _cards.Keys.Where(id => !live.Contains(id)).ToList())
            {
                _cards.Remove(gone);
            }

            int resumed = 0, reassigned = 0;
            foreach (var card in cards.OrderBy(c => c.UpdatedAt).ThenBy(c => c.TaskId))
            {
                if (resumed >= options.MaxResumesPerPass)
                {
                    break;
                }

                switch (await TryReviveAsync(card, now, ct).ConfigureAwait(false))
                {
                    case Outcome.Resumed:
                        resumed++;
                        break;
                    case Outcome.Reassigned:
                        reassigned++;
                        break;
                    default:
                        break;
                }
            }

            return new RevivePassResult(resumed, _cards.Count, reassigned);
        }
        finally
        {
            _gate.Release();
        }
    }

    private enum Outcome
    {
        None,
        Resumed,
        Reassigned,
    }

    private async Task<Outcome> TryReviveAsync(ReviveCard card, DateTimeOffset now, CancellationToken ct)
    {
        if (!_cards.TryGetValue(card.TaskId, out var entry))
        {
            entry = new Entry(card.OwnerAgentId, card.Version);
            _cards[card.TaskId] = entry;
        }

        if (entry.Owner != card.OwnerAgentId || entry.Version != card.Version)
        {
            // The card moved: a change since our last resume means that resume (or the agent) made progress.
            if (entry.Owner != card.OwnerAgentId)
            {
                entry.Resumes.Clear();
                entry.Counter = 0;
            }

            entry.Misses = 0;
            entry.FirstAtVersion = null;
            entry.CountAtVersion = 0;
            entry.Owner = card.OwnerAgentId;
            entry.Version = card.Version;
            entry.IdleSince = null;
        }

        if (!await world.IsActiveAsync(card.OwnerAgentId, ct).ConfigureAwait(false)
            || !world.WakeAllowed(card.OwnerAgentId)
            || await world.HasQueuedWorkAsync(card.OwnerAgentId, ct).ConfigureAwait(false))
        {
            entry.IdleSince = null;
            return Outcome.None;
        }

        if (options.ReassignAfter > TimeSpan.Zero
            && entry.FirstAtVersion is { } first && now - first >= options.ReassignAfter
            && entry.CountAtVersion >= options.MinResumesBeforeReassign)
        {
            var reason = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"stalled: no progress after {entry.CountAtVersion} resumes");
            if (await world.ReassignAsync(card.TaskId, card.Version, reason, ct).ConfigureAwait(false))
            {
                exclusions?.Exclude(card.TaskId, card.OwnerAgentId, now + options.ReassignAfter);
                _cards.Remove(card.TaskId);
                return Outcome.Reassigned;
            }

            return Outcome.None;
        }

        entry.IdleSince ??= now;
        var gap = options.GapFor(entry.Misses);
        if (now - entry.IdleSince < gap || now - card.UpdatedAt < gap)
        {
            return Outcome.None;
        }

        entry.Resumes.RemoveAll(t => now - t >= TimeSpan.FromDays(1));
        if (entry.Resumes.Count >= options.MaxResumesPerCardPerDay)
        {
            return Outcome.None;
        }

        var agentTimes = _byAgent.TryGetValue(card.OwnerAgentId, out var list) ? list : _byAgent[card.OwnerAgentId] = [];
        agentTimes.RemoveAll(t => now - t >= TimeSpan.FromHours(1));
        if (agentTimes.Count >= options.MaxResumesPerAgentPerHour)
        {
            return Outcome.None;
        }

        var written = false;
        for (var i = 0; i < _keyRetries && !written; i++)
        {
            entry.Counter++;
            written = await world.EnqueueReviveAsync(card.OwnerAgentId, card.TaskId, entry.Counter, ct).ConfigureAwait(false);
        }

        if (!written)
        {
            return Outcome.None;
        }

        // Same version as at the last resume means that resume changed nothing: widen the gap before the next one.
        entry.Misses = entry.RevivedAtVersion == card.Version ? entry.Misses + 1 : 0;
        entry.RevivedAtVersion = card.Version;
        entry.FirstAtVersion ??= now;
        entry.CountAtVersion++;
        entry.IdleSince = null;
        entry.Resumes.Add(now);
        agentTimes.Add(now);
        return Outcome.Resumed;
    }

    private sealed class Entry(Guid owner, long version)
    {
        public Guid Owner { get; set; } = owner;

        public long Version { get; set; } = version;

        public DateTimeOffset? IdleSince { get; set; }

        public long? RevivedAtVersion { get; set; }

        public DateTimeOffset? FirstAtVersion { get; set; }

        public int CountAtVersion { get; set; }

        public int Misses { get; set; }

        public int Counter { get; set; }

        public List<DateTimeOffset> Resumes { get; } = [];
    }
}
