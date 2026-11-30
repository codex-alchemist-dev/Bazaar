namespace Bazaar.Server.Mail.BuiltIn.Identity;

/// <summary>
/// Per-key limit on failed logins in a sliding window, the same style as the SMTP listener's address limiter: once a key has
/// <c>limit</c> failures inside the window it is blocked until the oldest failure ages out. The clock is injected, so tests move
/// time without waiting, and keys that stop failing are forgotten (swept when many keys build up), so memory stays bounded.
/// </summary>
internal sealed class FailureWindowLimiter<TKey>(int limit, TimeSpan window, TimeProvider clock)
    where TKey : notnull
{
    private const int _sweepAt = 4096;

    private readonly Lock _gate = new();
    private readonly Dictionary<TKey, Queue<DateTimeOffset>> _failures = [];

    /// <summary>True when the key already used up its failures in the window.</summary>
    public bool IsBlocked(TKey key)
    {
        lock (_gate)
        {
            return Prune(key, clock.GetUtcNow()) >= limit;
        }
    }

    /// <summary>Records one failure and returns how many the key now has inside the window.</summary>
    public int RecordFailure(TKey key)
    {
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            if (_failures.Count >= _sweepAt)
            {
                foreach (var stale in _failures.Keys.ToArray())
                {
                    Prune(stale, now);
                }
            }

            Prune(key, now);
            if (!_failures.TryGetValue(key, out var queue))
            {
                queue = new Queue<DateTimeOffset>();
                _failures[key] = queue;
            }

            queue.Enqueue(now);
            return queue.Count;
        }
    }

    private int Prune(TKey key, DateTimeOffset now)
    {
        if (!_failures.TryGetValue(key, out var queue))
        {
            return 0;
        }

        while (queue.Count > 0 && now - queue.Peek() >= window)
        {
            queue.Dequeue();
        }

        if (queue.Count == 0)
        {
            _failures.Remove(key);
        }

        return queue.Count;
    }
}
