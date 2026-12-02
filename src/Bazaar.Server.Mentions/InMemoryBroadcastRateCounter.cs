using Bazaar.Server.Gc.Mentions;

namespace Bazaar.Server.Mentions;

/// <summary>
/// The broadcast rate counter: a sliding one-hour window of timestamps per (GC, sender), held in memory. [PROPOSED] docs/design/01
/// "Mentions" says "counter" without a store; a restart resets the window, so a sender can post the hourly rate again after one.
/// A Postgres-backed count can replace this behind <see cref="IBroadcastRateCounter"/>.
/// </summary>
public sealed class InMemoryBroadcastRateCounter(TimeProvider? clock = null) : IBroadcastRateCounter
{
    private static readonly TimeSpan _window = TimeSpan.FromHours(1);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Dictionary<(Guid Gc, Guid Sender), Queue<DateTimeOffset>> _hits = [];
    private readonly object _gate = new();

    /// <inheritdoc />
    public int CountInLastHour(Guid gcId, Guid senderId)
    {
        lock (_gate)
        {
            return Trim(gcId, senderId)?.Count ?? 0;
        }
    }

    /// <inheritdoc />
    public void Record(Guid gcId, Guid senderId)
    {
        lock (_gate)
        {
            var queue = Trim(gcId, senderId);
            if (queue is null)
            {
                queue = new Queue<DateTimeOffset>();
                _hits[(gcId, senderId)] = queue;
            }

            queue.Enqueue(_clock.GetUtcNow());
        }
    }

    // Drops hits older than the window; removes an emptied key so the map does not grow without bound.
    private Queue<DateTimeOffset>? Trim(Guid gcId, Guid senderId)
    {
        if (!_hits.TryGetValue((gcId, senderId), out var queue))
            return null;
        var cutoff = _clock.GetUtcNow() - _window;
        while (queue.Count > 0 && queue.Peek() <= cutoff)
            queue.Dequeue();
        if (queue.Count == 0)
        {
            _hits.Remove((gcId, senderId));
            return null;
        }

        return queue;
    }
}
