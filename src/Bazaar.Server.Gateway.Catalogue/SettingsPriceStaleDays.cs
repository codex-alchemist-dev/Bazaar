using Bazaar.Server.Gateway.Usage;
using Cdax.Settings;

namespace Bazaar.Server.Gateway.Catalogue;

/// <summary>
/// <see cref="IPriceStaleDaysSource"/> over the settings store (doc 23, <c>usage.price_stale_days</c>). <see cref="Current"/> never
/// waits: it returns the last value read and, when that is older than the refresh interval, starts one background read, so a change
/// made at run time reaches the cost calculator within one interval. Until the first read, and whenever the store holds the key's
/// default, the value is the one seeded from <c>Bazaar:Gateway:PriceTable:StaleDays</c> (the store cannot say whether a value of exactly
/// the default was set on purpose). A stored value that is invalid, or a store that fails, keeps the last good value.
/// </summary>
public sealed class SettingsPriceStaleDays : IPriceStaleDaysSource
{
    /// <summary>How long a read stays fresh.</summary>
    public static readonly TimeSpan DefaultRefresh = TimeSpan.FromSeconds(30);

    private readonly ISettingStore _store;
    private readonly int _configured;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _refresh;
    private int _current;
    private long _readAtTicks;
    private int _reading;

    /// <summary>Builds it. <paramref name="configured"/> is the config-key value (1 or more).</summary>
    public SettingsPriceStaleDays(ISettingStore store, int configured, TimeProvider? clock = null, TimeSpan? refresh = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentOutOfRangeException.ThrowIfLessThan(configured, 1);
        _store = store;
        _configured = configured;
        _clock = clock ?? TimeProvider.System;
        _refresh = refresh ?? DefaultRefresh;
        _current = configured;
        _readAtTicks = long.MinValue;
    }

    /// <inheritdoc />
    public int Current
    {
        get
        {
            var now = _clock.GetUtcNow().UtcTicks;
            var readAt = Volatile.Read(ref _readAtTicks);
            if ((readAt == long.MinValue || now - readAt >= _refresh.Ticks) && Interlocked.CompareExchange(ref _reading, 1, 0) == 0)
            {
                _ = Task.Run(() => RefreshAsync(CancellationToken.None));
            }

            return Volatile.Read(ref _current);
        }
    }

    /// <summary>Reads the store once and updates the value. Exposed so a host (and tests) can refresh on demand.</summary>
    public async Task RefreshAsync(CancellationToken ct)
    {
        Volatile.Write(ref _reading, 1);
        try
        {
            var stored = await _store.GetAsync(CatalogueSettings.PriceStaleDays, cancellationToken: ct).ConfigureAwait(false);
            Volatile.Write(ref _current, stored == PriceStaleDays.Default ? _configured : stored);
        }
        catch (Exception ex) when (ex is InvalidSettingValueException or InvalidOperationException or IOException or TimeoutException)
        {
            // Keep the last good value; the next interval tries again.
        }
        finally
        {
            Volatile.Write(ref _readAtTicks, _clock.GetUtcNow().UtcTicks);
            Volatile.Write(ref _reading, 0);
        }
    }
}
