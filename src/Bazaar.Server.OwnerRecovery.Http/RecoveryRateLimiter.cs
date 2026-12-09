using System.Collections.Concurrent;

namespace Bazaar.Server.OwnerRecovery.Http;

/// <summary>
/// A small fixed-window limiter for the unauthenticated routes, keyed by caller address or member id. It has its own state, so it
/// cannot be spent from or starved by any other traffic. The table is bounded: past the cap, expired windows are swept first and,
/// if it is still full, new keys are refused (fail closed).
/// </summary>
public sealed class RecoveryRateLimiter(OwnerRecoveryHttpOptions options, TimeProvider time)
{
    private const int _maxKeys = 20_000;
    private static readonly TimeSpan _window = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, Window> _windows = new(StringComparer.Ordinal);

    private sealed class Window(DateTimeOffset start)
    {
        public DateTimeOffset Start = start;
        public int Count;
    }

    /// <summary>Takes one request for an address. False means limited; <paramref name="retryAfterSeconds"/> says when to retry.</summary>
    public bool TryAcquireIp(string address, out int retryAfterSeconds) =>
        TryAcquire("ip:" + address, Math.Max(1, options.MaxRequestsPerMinutePerIp), out retryAfterSeconds);

    /// <summary>Takes one request for a member id.</summary>
    public bool TryAcquireMember(string memberId, out int retryAfterSeconds) =>
        TryAcquire("m:" + memberId, Math.Max(1, options.MaxRequestsPerMinutePerMember), out retryAfterSeconds);

    private bool TryAcquire(string key, int limit, out int retryAfterSeconds)
    {
        var now = time.GetUtcNow();
        if (_windows.Count >= _maxKeys && !_windows.ContainsKey(key))
        {
            Sweep(now);
            if (_windows.Count >= _maxKeys)
            {
                retryAfterSeconds = (int)_window.TotalSeconds;
                return false;
            }
        }

        var w = _windows.GetOrAdd(key, _ => new Window(now));
        lock (w)
        {
            if (now - w.Start >= _window)
            {
                w.Start = now;
                w.Count = 0;
            }

            if (w.Count >= limit)
            {
                retryAfterSeconds = Math.Max(1, (int)Math.Ceiling((w.Start + _window - now).TotalSeconds));
                return false;
            }

            w.Count++;
            retryAfterSeconds = 0;
            return true;
        }
    }

    private void Sweep(DateTimeOffset now)
    {
        foreach (var (key, w) in _windows)
        {
            bool expired;
            lock (w)
            {
                expired = now - w.Start >= _window;
            }

            if (expired)
            {
                _windows.TryRemove(key, out _);
            }
        }
    }
}
