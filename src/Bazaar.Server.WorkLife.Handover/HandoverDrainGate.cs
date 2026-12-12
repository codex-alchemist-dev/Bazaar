using System.Collections.Concurrent;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.WorkLife.Scheduler.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.WorkLife.Handover;

/// <summary>
/// The drain checklist of docs/design/09 ("Handover note and daily plan", "Home GC and wrap-up turn"). Wraps the scheduler's gate. DRAINING ends
/// when the inner gate is done (no live turn lease), the one wrap-up turn has run (or was skipped, or timed out) and the handover note is
/// posted. A note that fails to post is retried on the next tick, up to <see cref="HandoverOptions.MaxDrainAttempts"/> ticks, then the drain
/// completes without it so a missing GC never strands the shift cycle.
/// </summary>
public sealed class HandoverDrainGate(
    IDrainGate inner,
    IHandoverPoster poster,
    HandoverOptions options,
    TimeProvider time,
    IHandoverCardSource cards,
    WrapUpRegistry registry,
    IInboxStore? inbox = null,
    ILogger<HandoverDrainGate>? logger = null) : IDrainGate
{
    private const string _holder = "handover-gate";
    private const int _quietTicks = 2;

    private readonly ILogger _log = (ILogger?)logger ?? NullLogger.Instance;
    private readonly ConcurrentDictionary<Guid, Episode> _episodes = new();

    /// <inheritdoc />
    public async ValueTask<bool> IsDrainCompleteAsync(Guid agentId, CancellationToken ct)
    {
        if (!await inner.IsDrainCompleteAsync(agentId, ct).ConfigureAwait(false))
        {
            return false;
        }

        if (!options.Enabled)
        {
            return true;
        }

        var episode = _episodes.GetOrAdd(agentId, _ => new Episode(Guid.NewGuid(), time.GetUtcNow()));
        if (episode.Phase != Phase.Note && !await WrapUpAsync(agentId, episode, ct).ConfigureAwait(false))
        {
            return false;
        }

        Exception? failure = null;
        try
        {
            if (await poster.PostNoteAsync(agentId, episode.Id, episode.StartedAt, episode.Outcome, ct).ConfigureAwait(false) != HandoverPostOutcome.Failed)
            {
                _episodes.TryRemove(agentId, out _);
                return true;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            failure = ex;
        }

        if (++episode.Attempts < HandoverOptions.MaxDrainAttempts)
        {
            return false;
        }

        HandoverLog.NoteGaveUp(_log, failure, agentId, episode.Attempts);
        _episodes.TryRemove(agentId, out _);
        return true;
    }

    /// <summary>Runs the wrap-up phase one tick. True when it is over and the note may be posted.</summary>
    private async Task<bool> WrapUpAsync(Guid agentId, Episode episode, CancellationToken ct)
    {
        try
        {
            if (episode.Phase == Phase.Start)
            {
                if (!options.WrapUpEnabled || inbox is null
                    || (await cards.ListOpenAsync(agentId, ct).ConfigureAwait(false)).Count == 0)
                {
                    return Finish(agentId, episode, WrapUpOutcome.Skipped);
                }

                // A wrap-up item that is already pending (a restart during the drain) is adopted, not enqueued twice.
                if (await PendingItemAsync(agentId, ct).ConfigureAwait(false) is null)
                {
                    var priority = (short)InboxPriority.Rank(InboxKind.WrapUp);
                    await inbox.EnqueueAsync(new InboxEnqueue(agentId, InboxKind.WrapUp, priority, SourceRef: "wrapup:" + episode.Id.ToString("N")), ct).ConfigureAwait(false);
                }

                registry.Allow(agentId);
                episode.Phase = Phase.Waiting;
                episode.WaitingSince = time.GetUtcNow();
                return false;
            }

            var pending = await PendingItemAsync(agentId, ct).ConfigureAwait(false);
            if (pending is not null)
            {
                if (time.GetUtcNow() - episode.WaitingSince < options.WrapUpMax)
                {
                    return false;
                }

                // Withdraw the item so a stale instruction never wakes the next shift.
                var ids = await inbox!.ClaimByIdAsync(agentId, _holder, [pending.InboxItemId], ct).ConfigureAwait(false);
                if (ids.Count > 0)
                {
                    await inbox.CompleteAsync(_holder, ids, ct).ConfigureAwait(false);
                }

                return Finish(agentId, episode, WrapUpOutcome.TimedOut);
            }

            // Not pending and no live lease (the inner gate said so): the turn ran. Two quiet ticks in a row, so the gap between a claim and
            // the turn's lease never reads as done.
            return ++episode.Quiet >= _quietTicks ? Finish(agentId, episode, WrapUpOutcome.Ran) : false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            HandoverLog.WrapUpFailed(_log, ex, agentId);
            return Finish(agentId, episode, WrapUpOutcome.Skipped);
        }
    }

    private bool Finish(Guid agentId, Episode episode, WrapUpOutcome outcome)
    {
        registry.Revoke(agentId);
        episode.Phase = Phase.Note;
        episode.Outcome = outcome;
        return true;
    }

    private async Task<InboxRow?> PendingItemAsync(Guid agentId, CancellationToken ct) =>
        (await inbox!.PeekDueAsync(agentId, 50, ct).ConfigureAwait(false)).FirstOrDefault(r => r.Kind == InboxKind.WrapUp);

    private enum Phase
    {
        Start,
        Waiting,
        Note,
    }

    private sealed class Episode(Guid id, DateTimeOffset startedAt)
    {
        public Guid Id { get; } = id;

        public DateTimeOffset StartedAt { get; } = startedAt;

        public Phase Phase { get; set; }

        public WrapUpOutcome Outcome { get; set; }

        public DateTimeOffset WaitingSince { get; set; }

        public int Quiet { get; set; }

        public int Attempts { get; set; }
    }
}
