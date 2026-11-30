using System.Net;

namespace Bazaar.Server.Mail.BuiltIn.Limits;

/// <summary>
/// Caps open connections: one global cap across both listeners and one cap per client address. A connection that would pass a cap is
/// refused before any SMTP is spoken. The lease frees the slot when disposed, and disposing twice frees it once.
/// </summary>
internal sealed class ConnectionGate(int global, int perIp)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<IPAddress, int> _perIp = [];
    private int _total;

    /// <summary>Open connections now.</summary>
    public int Open
    {
        get
        {
            lock (_gate)
            {
                return _total;
            }
        }
    }

    /// <summary>Takes a slot, or returns null when the global or the per-address cap is reached.</summary>
    public Lease? TryAcquire(IPAddress remote)
    {
        ArgumentNullException.ThrowIfNull(remote);
        var key = remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote;
        lock (_gate)
        {
            if (_total >= global)
            {
                return null;
            }

            _perIp.TryGetValue(key, out var count);
            if (count >= perIp)
            {
                return null;
            }

            _perIp[key] = count + 1;
            _total++;
        }

        return new Lease(this, key);
    }

    private void Release(IPAddress key)
    {
        lock (_gate)
        {
            _total--;
            if (_perIp.TryGetValue(key, out var count))
            {
                if (count <= 1)
                {
                    _perIp.Remove(key);
                }
                else
                {
                    _perIp[key] = count - 1;
                }
            }
        }
    }

    /// <summary>One held connection slot.</summary>
    public sealed class Lease : IDisposable
    {
        private readonly ConnectionGate _owner;
        private readonly IPAddress _key;
        private int _released;

        internal Lease(ConnectionGate owner, IPAddress key)
        {
            _owner = owner;
            _key = key;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                _owner.Release(_key);
            }
        }
    }
}
