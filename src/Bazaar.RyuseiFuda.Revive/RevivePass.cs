using System.Globalization;

namespace Bazaar.RyuseiFuda.Revive;

/// <summary>What one pass did, for the log and the tests.</summary>
public sealed record RevivePassResult(int Revived, int Tracked, int Reassigned = 0);

/// <summary>
/// The revive pass (docs/design/12, "Resume of stalled In progress cards" [PROPOSED]). It re-wakes the owner of an In progress card that has
/// no queued or running wake, after an idle gap, within per-card, per-agent and per-pass caps, and after <see cref="ReviveOptions.ReassignAfter"/>
/// hands a card that made no progress back to Ready. Everything but the idle timer is read from <see cref="IReviveLedger"/>, so caps, gap
/// doubling and the timeout survive a restart. Passes are serialised in this process; the ledger's key makes two servers safe.
/// </summary>
public sealed class RevivePass(IReviveWorld world, ReviveOptions options, TimeProvider time, IReviveLedger ledger, ICardOfferExclusions? exclusions = null, IReviveNotices? notices = null) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<Guid, DateTimeOffset> _idleSince = [];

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
            foreach (var gone in _idleSince.Keys.Where(id => !live.Contains(id)).ToList())
            {
                _idleSince.Remove(gone);
            }

            var rows = (await ledger.ListForTasksAsync(live, ct).ConfigureAwait(false)).ToLookup(r => r.TaskId);
            var perAgentHour = (await ledger.ListSinceAsync(now - TimeSpan.FromHours(1), ct).ConfigureAwait(false))
                .GroupBy(r => r.AgentId).ToDictionary(g => g.Key, g => g.Count());

            int resumed = 0, reassigned = 0;
            foreach (var card in cards.OrderBy(c => c.UpdatedAt).ThenBy(c => c.TaskId))
            {
                if (resumed >= options.MaxResumesPerPass)
                {
                    break;
                }

                switch (await TryReviveAsync(card, rows[card.TaskId].ToList(), perAgentHour, now, ct).ConfigureAwait(false))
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

            return new RevivePassResult(resumed, _idleSince.Count, reassigned);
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

    private async Task<Outcome> TryReviveAsync(
        ReviveCard card, List<ReviveRecord> history, Dictionary<Guid, int> perAgentHour, DateTimeOffset now, CancellationToken ct)
    {
        if (!await world.IsActiveAsync(card.OwnerAgentId, ct).ConfigureAwait(false)
            || !world.WakeAllowed(card.OwnerAgentId)
            || await world.HasQueuedWorkAsync(card.OwnerAgentId, ct).ConfigureAwait(false))
        {
            _idleSince.Remove(card.TaskId);
            return Outcome.None;
        }

        // Rows of this owner at the card's current version: a changed card or a new owner starts the count again.
        var atVersion = history.Where(r => r.AgentId == card.OwnerAgentId && r.CardVersion == card.Version).ToList();
        if (options.ReassignAfter > TimeSpan.Zero
            && atVersion.Count >= options.MinResumesBeforeReassign
            && now - atVersion.Min(r => r.At) >= options.ReassignAfter)
        {
            var reason = string.Create(CultureInfo.InvariantCulture, $"stalled: no progress after {atVersion.Count} resumes");
            if (await world.ReassignAsync(card.TaskId, card.Version, reason, ct).ConfigureAwait(false))
            {
                if (exclusions is not null)
                {
                    await exclusions.ExcludeAsync(card.TaskId, card.OwnerAgentId, now + options.ReassignAfter, ct).ConfigureAwait(false);
                }

                _idleSince.Remove(card.TaskId);
                await SayAsync(() => notices!.HandBackAsync(card, atVersion.Count, reason, ct)).ConfigureAwait(false);
                return Outcome.Reassigned;
            }

            return Outcome.None;
        }

        if (!_idleSince.TryGetValue(card.TaskId, out var since))
        {
            since = now;
            _idleSince[card.TaskId] = now;
        }

        // The first resume at a version has no earlier one to compare, so the gap widens from the second.
        var gap = options.GapFor(Math.Max(0, atVersion.Count - 1));
        if (now - since < gap || now - card.UpdatedAt < gap)
        {
            return Outcome.None;
        }

        var today = history.Count(r => now - r.At < TimeSpan.FromDays(1));
        if (today >= options.MaxResumesPerCardPerDay
            || (perAgentHour.TryGetValue(card.OwnerAgentId, out var hour) && hour >= options.MaxResumesPerAgentPerHour))
        {
            return Outcome.None;
        }

        // Reserve the number first: a duplicate (task, n) means another pass took it, and nothing is written twice.
        var n = history.Count == 0 ? 1 : history.Max(r => r.N) + 1;
        if (!await ledger.TryAddAsync(new ReviveRecord(card.TaskId, n, card.OwnerAgentId, card.Version, now), ct).ConfigureAwait(false))
        {
            return Outcome.None;
        }

        perAgentHour[card.OwnerAgentId] = perAgentHour.GetValueOrDefault(card.OwnerAgentId) + 1;
        _idleSince.Remove(card.TaskId);
        await world.EnqueueReviveAsync(card.OwnerAgentId, card.TaskId, n, ct).ConfigureAwait(false);
        await SayAsync(() => notices!.ResumeAsync(card, n, now - since, ct)).ConfigureAwait(false);
        return Outcome.Resumed;
    }

    // The chat line is the visible half of the wake (owner ruling 2026-12-12: GCs are visual). The board change and the wake stand when the line cannot be posted.
    private async Task SayAsync(Func<Task> post)
    {
        if (notices is null)
        {
            return;
        }

        try
        {
            await post().ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Deliberately swallowed: a failed line must not undo or repeat the move; the pass logs nothing here because the next pass has nothing to retry (the key makes a repeat a no-op).
        }
    }
}
