namespace Bazaar.Kodo.Sentinel;

/// <summary>
/// The crash-loop rule of doc 46 section 7.1: a number of starts inside a window. The sentinel stops restarting Kodo when it trips, so
/// a loop cannot hide behind the backoff, and says so in the status file. Pure apart from the injected clock; thread-safe.
/// </summary>
public sealed class CrashLoopDetector(int starts, TimeSpan window, TimeProvider time)
{
    private readonly Queue<DateTimeOffset> _starts = new();
    private readonly object _gate = new();

    /// <summary>Records one start of Kodo and returns true when it makes a crash loop.</summary>
    public bool RecordStart()
    {
        lock (_gate)
        {
            DateTimeOffset now = time.GetUtcNow();
            _starts.Enqueue(now);
            while (_starts.Count > 0 && now - _starts.Peek() > window)
            {
                _starts.Dequeue();
            }

            return _starts.Count >= starts;
        }
    }
}
