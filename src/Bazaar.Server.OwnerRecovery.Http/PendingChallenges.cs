using System.Collections.Concurrent;

namespace Bazaar.Server.OwnerRecovery.Http;

/// <summary>
/// Challenges issued to registered members before any case exists (the one for initiating). The nonce becomes the case's nonce when the
/// initiation is accepted. In memory on purpose: a restart only means the member asks again. One entry per member, bounded, expiring.
/// </summary>
public sealed class PendingChallenges(OwnerRecoveryHttpOptions options, TimeProvider time)
{
    private const int _maxEntries = 1024;

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>A pending challenge: the case id it is for, its nonce and when it lapses.</summary>
    public sealed record Entry(string CaseId, byte[] Nonce, DateTimeOffset ExpiresAt);

    /// <summary>Issues (and replaces) the member's pending challenge. Null when the table is full of live entries.</summary>
    public Entry? Issue(string memberId)
    {
        var now = time.GetUtcNow();
        if (_entries.Count >= _maxEntries && !_entries.ContainsKey(memberId))
        {
            foreach (var (key, value) in _entries)
            {
                if (value.ExpiresAt <= now)
                {
                    _entries.TryRemove(key, out _);
                }
            }

            if (_entries.Count >= _maxEntries)
            {
                return null;
            }
        }

        var entry = new Entry(
            Guid.NewGuid().ToString("N"),
            System.Security.Cryptography.RandomNumberGenerator.GetBytes(32),
            now + TimeSpan.FromMinutes(Math.Max(1, options.PendingChallengeMinutes)));
        _entries[memberId] = entry;
        return entry;
    }

    /// <summary>The member's live pending challenge, or null.</summary>
    public Entry? Get(string memberId) =>
        _entries.TryGetValue(memberId, out var e) && e.ExpiresAt > time.GetUtcNow() ? e : null;

    /// <summary>Drops the member's pending challenge (single use).</summary>
    public void Remove(string memberId) => _entries.TryRemove(memberId, out _);
}
