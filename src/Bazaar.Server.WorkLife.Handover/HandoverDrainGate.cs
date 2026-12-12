using System.Collections.Concurrent;
using Bazaar.Server.WorkLife.Scheduler.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.WorkLife.Handover;

/// <summary>
/// The drain checklist of docs/design/09 ("Handover note and daily plan"). Wraps the scheduler's gate: DRAINING ends when the inner gate
/// is done (no live turn lease) and the handover note is posted. A post that fails is retried on the next tick, up to
/// <see cref="HandoverOptions.MaxDrainAttempts"/> ticks, then the drain completes without a note so a missing GC never strands the shift cycle.
/// </summary>
public sealed class HandoverDrainGate(
    IDrainGate inner,
    IHandoverPoster poster,
    HandoverOptions options,
    TimeProvider time,
    ILogger<HandoverDrainGate>? logger = null) : IDrainGate
{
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
        Exception? failure = null;
        try
        {
            if (await poster.PostNoteAsync(agentId, episode.Id, episode.StartedAt, ct).ConfigureAwait(false) != HandoverPostOutcome.Failed)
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

    private sealed class Episode(Guid id, DateTimeOffset startedAt)
    {
        public Guid Id { get; } = id;

        public DateTimeOffset StartedAt { get; } = startedAt;

        public int Attempts { get; set; }
    }
}
