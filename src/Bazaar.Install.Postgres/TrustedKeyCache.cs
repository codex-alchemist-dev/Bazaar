using Bazaar.Install.Trust;

namespace Bazaar.Install.Postgres;

/// <summary>
/// A short-lived, per-store cache of loaded trusted keys, so a lookup does not query the database for every signature check.
/// A cached entry lives for the TTL at most; a revocation made in another process therefore takes effect within the TTL. Misses are
/// not cached, so a key added elsewhere is seen at once. A replaced or expired entry disposes its <see cref="System.Security.Cryptography.ECDsa"/>,
/// because the store owns every key it hands out.
/// </summary>
internal sealed class TrustedKeyCache
{
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _ttl;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    private sealed record Entry(TrustedModuleKey Key, DateTimeOffset ExpiresAt);

    public TrustedKeyCache(TimeProvider timeProvider, TimeSpan ttl)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ttl, TimeSpan.Zero);
        _timeProvider = timeProvider;
        _ttl = ttl;
    }

    /// <summary>Returns the cached key while it is fresh; otherwise calls <paramref name="load"/> and caches a non-null result.</summary>
    /// <remarks>Loading happens under the gate, so two racing misses cannot load and dispose the same key twice.</remarks>
    public TrustedModuleKey? GetOrLoad(string keyId, Func<string, TrustedModuleKey?> load)
    {
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();
            if (_entries.TryGetValue(keyId, out var entry))
            {
                if (now < entry.ExpiresAt)
                {
                    return entry.Key;
                }

                _entries.Remove(keyId);
                entry.Key.PublicKey.Dispose();
            }

            var loaded = load(keyId);
            if (loaded is not null)
            {
                _entries[keyId] = new Entry(loaded, now + _ttl);
            }

            return loaded;
        }
    }

    /// <summary>Drops the cached entry for the id, if any, and disposes its key.</summary>
    public void Invalidate(string keyId)
    {
        lock (_gate)
        {
            if (_entries.Remove(keyId, out var entry))
            {
                entry.Key.PublicKey.Dispose();
            }
        }
    }
}
