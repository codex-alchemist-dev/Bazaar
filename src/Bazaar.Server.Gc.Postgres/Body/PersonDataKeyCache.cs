using System.Security.Cryptography;
using Bazaar.Server.Gc.Body;

namespace Bazaar.Server.Gc.Postgres;

/// <summary>
/// A small in-memory cache of opened (unwrapped) person data keys, keyed by key id (docs/design/01 "Behaviour", read scaling; the
/// audit's per-message KEK lookup). It exists so that a page of messages by few authors opens with one key lookup per author, not
/// one per message. Security rules, in order of weight:
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Only a key that was just read from <c>person_key</c> as live is stored. A destroyed or unknown key is never stored, and a
/// destroyed result evicts any entry for that id.</item>
/// <item>An entry lives at most <see cref="Ttl"/> (default 15 seconds, capped at <see cref="MaxTtl"/>), so a shred made by another
/// process takes effect within that time even if nobody calls <see cref="Invalidate"/>. A shred made in this process calls
/// <see cref="Invalidate"/> or <see cref="InvalidateAll"/> through <see cref="IDataKeyInvalidator"/> and takes effect at once.</item>
/// <item>The cache is bounded by <see cref="MaxEntries"/>; when it is full the entry closest to expiry is dropped.</item>
/// <item>Cached bytes are zeroed when an entry expires, is evicted or is invalidated; callers receive a copy and zero their own.</item>
/// <item>A time to live of zero or less switches the cache off, which is the previous behaviour (no cache).</item>
/// </list>
/// </remarks>
public sealed class PersonDataKeyCache : IDataKeyInvalidator
{
    /// <summary>The default time to live.</summary>
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromSeconds(15);

    /// <summary>The longest time to live a configuration may ask for.</summary>
    public static readonly TimeSpan MaxTtl = TimeSpan.FromMinutes(5);

    /// <summary>The default hard cap on entries.</summary>
    public const int DefaultMaxEntries = 1024;

    /// <summary>The largest cap a configuration may ask for.</summary>
    public const int MaxMaxEntries = 100_000;

    private readonly Dictionary<Guid, Entry> _entries = [];
    private readonly Lock _gate = new();
    private readonly TimeProvider _time;

    /// <summary>Creates a cache. A <paramref name="ttl"/> of zero or less disables it; larger values are capped at <see cref="MaxTtl"/>.</summary>
    public PersonDataKeyCache(TimeSpan ttl, int maxEntries, TimeProvider? time = null)
    {
        Ttl = ttl <= TimeSpan.Zero ? TimeSpan.Zero : ttl > MaxTtl ? MaxTtl : ttl;
        MaxEntries = Math.Clamp(maxEntries, 1, MaxMaxEntries);
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The effective time to live; zero means the cache is off.</summary>
    public TimeSpan Ttl { get; }

    /// <summary>The effective hard cap on entries.</summary>
    public int MaxEntries { get; }

    /// <summary>How many entries are held now (expired ones count until the next touch).</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>Returns a copy of the live cached key, or <c>null</c> on a miss or an expired entry (which is dropped).</summary>
    public byte[]? TryGet(Guid keyId)
    {
        if (Ttl == TimeSpan.Zero)
        {
            return null;
        }

        lock (_gate)
        {
            if (!_entries.TryGetValue(keyId, out var entry))
            {
                return null;
            }

            if (_time.GetUtcNow() >= entry.ExpiresAt)
            {
                Remove(keyId, entry);
                return null;
            }

            return (byte[])entry.Key.Clone();
        }
    }

    /// <summary>Stores a copy of a key that was just read as live. Does nothing when the cache is off.</summary>
    public void Set(Guid keyId, byte[] dataKey)
    {
        ArgumentNullException.ThrowIfNull(dataKey);
        if (Ttl == TimeSpan.Zero)
        {
            return;
        }

        lock (_gate)
        {
            var now = _time.GetUtcNow();
            if (_entries.TryGetValue(keyId, out var old))
            {
                Remove(keyId, old);
            }

            if (_entries.Count >= MaxEntries)
            {
                EvictExpired(now);
            }

            if (_entries.Count >= MaxEntries)
            {
                var soonest = _entries.MinBy(p => p.Value.ExpiresAt);
                Remove(soonest.Key, soonest.Value);
            }

            _entries[keyId] = new Entry((byte[])dataKey.Clone(), now + Ttl);
        }
    }

    /// <inheritdoc />
    public void Invalidate(Guid keyId)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(keyId, out var entry))
            {
                Remove(keyId, entry);
            }
        }
    }

    /// <inheritdoc />
    public void InvalidateAll()
    {
        lock (_gate)
        {
            foreach (var entry in _entries.Values)
            {
                CryptographicOperations.ZeroMemory(entry.Key);
            }

            _entries.Clear();
        }
    }

    private void EvictExpired(DateTimeOffset now)
    {
        foreach (var pair in _entries.Where(p => now >= p.Value.ExpiresAt).ToList())
        {
            Remove(pair.Key, pair.Value);
        }
    }

    private void Remove(Guid keyId, Entry entry)
    {
        CryptographicOperations.ZeroMemory(entry.Key);
        _entries.Remove(keyId);
    }

    private sealed record Entry(byte[] Key, DateTimeOffset ExpiresAt);
}

/// <summary>
/// Opens a data key by id through a <see cref="PersonDataKeyCache"/> in front of a loader (the database read plus the KEK unwrap).
/// The loader returns <c>null</c> for a destroyed key and throws for an unknown one; both outcomes bypass and clear the cache, so a
/// shredded key fails closed. With no cache the loader runs every time.
/// </summary>
public sealed class CachedDataKeyResolver(PersonDataKeyCache? cache, Func<Guid, CancellationToken, ValueTask<byte[]?>> load)
{
    /// <summary>Returns a private copy of the data key (the caller zeroes it), or <c>null</c> when the key is destroyed.</summary>
    public async ValueTask<byte[]?> ResolveAsync(Guid keyId, CancellationToken ct)
    {
        if (cache?.TryGet(keyId) is { } hit)
        {
            return hit;
        }

        byte[]? loaded;
        try
        {
            loaded = await load(keyId, ct).ConfigureAwait(false);
        }
        catch
        {
            cache?.Invalidate(keyId);
            throw;
        }

        if (loaded is null)
        {
            cache?.Invalidate(keyId);
            return null;
        }

        cache?.Set(keyId, loaded);
        return loaded;
    }
}
