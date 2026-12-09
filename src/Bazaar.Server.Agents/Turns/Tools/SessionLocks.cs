using System.Collections.Concurrent;

namespace Bazaar.Server.Agents.Turns.Tools;

/// <summary>
/// One async lock per session id, so the read-merge-write of a session's taint is never interleaved with another call's in the same
/// session (doc 17, parallel read tools). A turn runs under one agent lease in one process, so an in-process lock is enough. An entry
/// exists only while someone holds or waits for it, so the table stays as small as the number of calls in flight.
/// </summary>
public sealed class SessionLocks
{
    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();

    /// <summary>Waits for the session's lock. Dispose the result to release it.</summary>
    public async ValueTask<IDisposable> AcquireAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        Entry entry;
        while (true)
        {
            entry = _entries.GetOrAdd(sessionId, static _ => new Entry());
            lock (entry)
            {
                if (!entry.Retired)
                {
                    entry.Users++;
                    break;
                }
            }
        }

        try
        {
            await entry.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            Leave(sessionId, entry);
            throw;
        }

        return new Releaser(this, sessionId, entry);
    }

    /// <summary>How many sessions currently have a lock entry. For tests.</summary>
    public int Count => _entries.Count;

    private void Leave(Guid sessionId, Entry entry)
    {
        lock (entry)
        {
            if (--entry.Users > 0)
                return;
            entry.Retired = true;
        }

        _entries.TryRemove(new KeyValuePair<Guid, Entry>(sessionId, entry));
    }

    private sealed class Entry
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public int Users;

        public bool Retired;
    }

    private sealed class Releaser(SessionLocks owner, Guid sessionId, Entry entry) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) != 0)
                return;
            entry.Gate.Release();
            owner.Leave(sessionId, entry);
        }
    }
}
