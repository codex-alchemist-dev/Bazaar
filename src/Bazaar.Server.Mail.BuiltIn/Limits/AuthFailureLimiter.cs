using System.Net;

namespace Bazaar.Server.Mail.BuiltIn.Limits;

/// <summary>
/// Per-address limit on failed logins in a sliding window (one hour by default). Once an address has <c>limit</c> failures inside
/// the window it is blocked until the oldest failure ages out, and a blocked address is not even asked to authenticate. The clock is
/// injected, so tests move time without waiting. Addresses that stop failing are forgotten.
/// </summary>
internal sealed class AuthFailureLimiter(int limit, TimeSpan window, TimeProvider clock)
{
    private const int _sweepAt = 4096;

    private readonly Lock _gate = new();
    private readonly Dictionary<IPAddress, Queue<DateTimeOffset>> _failures = [];

    /// <summary>True when the address already used up its failures in the window.</summary>
    public bool IsBlocked(IPAddress remote)
    {
        var key = Normalize(remote);
        lock (_gate)
        {
            return Prune(key, clock.GetUtcNow()) >= limit;
        }
    }

    /// <summary>Records one failed login for the address.</summary>
    public void RecordFailure(IPAddress remote)
    {
        var key = Normalize(remote);
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            if (_failures.Count >= _sweepAt)
            {
                // Bounded memory: many addresses failing once each are swept out as their window ends.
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
        }
    }

    private int Prune(IPAddress key, DateTimeOffset now)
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

    private static IPAddress Normalize(IPAddress remote) => remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote;
}
