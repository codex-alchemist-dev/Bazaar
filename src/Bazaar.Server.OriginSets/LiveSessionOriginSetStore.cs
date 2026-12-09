using System.Collections.Concurrent;

namespace Bazaar.Server.OriginSets;

/// <summary>
/// Per-session sets in server memory, by design: a browser session ends with the server (its guest browser does not outlive it), so there is nothing to restore. Each session holds at most <see cref="MaxDomains"/> read domains and as many write domains; more marks the
/// session <c>Overflowed</c>, which the check reads as "an unknown domain was read", so a full set can only block, never allow. The store holds at
/// most <see cref="MaxSessions"/> sessions: a session over that cap is overflowed from its first call. A finished session is dropped with <see cref="Forget"/>.
/// </summary>
public sealed class LiveSessionOriginSetStore : IOriginSetStore
{
    /// <summary>Most domains per set per session.</summary>
    public const int MaxDomains = 256;

    /// <summary>Most sessions held at once.</summary>
    public const int MaxSessions = 100_000;

    private static readonly OriginSets _empty = new(new HashSet<string>(), new HashSet<string>(), false);
    private static readonly OriginSets _overflowed = new(new HashSet<string>(), new HashSet<string>(), true);

    private readonly ConcurrentDictionary<string, SessionEntry> _sessions = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public OriginSets GetSets(string sessionKey)
    {
        ArgumentNullException.ThrowIfNull(sessionKey);
        return _sessions.TryGetValue(sessionKey, out var e) ? e.Snapshot() : _sessions.Count >= MaxSessions ? _overflowed : _empty;
    }

    /// <inheritdoc />
    public void AddRead(string sessionKey, string registrableDomain) => EntryFor(sessionKey)?.Add(true, registrableDomain);

    /// <inheritdoc />
    public void AddWrite(string sessionKey, string registrableDomain) => EntryFor(sessionKey)?.Add(false, registrableDomain);

    /// <inheritdoc />
    public void Forget(string sessionKey) => _sessions.TryRemove(sessionKey, out _);

    private SessionEntry? EntryFor(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (_sessions.TryGetValue(key, out var existing))
        {
            return existing;
        }

        // Over the session cap the new session is not stored; Get then reports it overflowed.
        return _sessions.Count >= MaxSessions ? null : _sessions.GetOrAdd(key, static _ => new SessionEntry());
    }

    private sealed class SessionEntry
    {
        private readonly HashSet<string> _read = new(StringComparer.Ordinal);
        private readonly HashSet<string> _write = new(StringComparer.Ordinal);
        private bool _overflow;

        public void Add(bool read, string domain)
        {
            lock (this)
            {
                var set = read ? _read : _write;
                if (set.Count >= MaxDomains && !set.Contains(domain))
                {
                    _overflow = true;
                    return;
                }

                set.Add(domain);
            }
        }

        public OriginSets Snapshot()
        {
            lock (this)
            {
                return new OriginSets(new HashSet<string>(_read, StringComparer.Ordinal), new HashSet<string>(_write, StringComparer.Ordinal), _overflow);
            }
        }
    }
}

/// <summary>
/// A small registrable-domain resolver: the last two labels, or the last three when the last two are a known two-level public suffix. It is an
/// approximation of the Public Suffix List and errs the safe way only when a list entry is missing (two unrelated sites under one suffix would be
/// grouped); a full list module can replace it through <see cref="IRegistrableDomainResolver"/>.
/// </summary>
public sealed class SimpleRegistrableDomainResolver : IRegistrableDomainResolver
{
    private static readonly HashSet<string> _twoLevelSuffixes = new(StringComparer.Ordinal)
    {
        "co.uk", "org.uk", "ac.uk", "gov.uk", "com.au", "net.au", "org.au", "co.jp", "ne.jp", "or.jp", "co.nz", "co.in", "com.br", "com.cn", "com.mx",
        "co.za", "com.sg", "com.hk", "com.ph", "com.tw", "github.io", "gitlab.io", "pages.dev", "workers.dev", "herokuapp.com", "vercel.app", "netlify.app",
        "blogspot.com", "appspot.com", "cloudfront.net", "azurewebsites.net",
    };

    /// <inheritdoc />
    public string Resolve(string host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var h = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (h.Length == 0 || System.Net.IPAddress.TryParse(h.Trim('[', ']'), out _))
        {
            return h;
        }

        var labels = h.Split('.');
        if (labels.Length <= 2)
        {
            return h;
        }

        var lastTwo = labels[^2] + "." + labels[^1];
        return _twoLevelSuffixes.Contains(lastTwo) ? string.Join('.', labels[^3..]) : lastTwo;
    }
}
