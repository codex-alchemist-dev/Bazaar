using System.Text.Json;
using Bazaar.Server.Gateway.Catalogue;
using Bazaar.Server.Gateway.Usage;
using Cdax.Settings;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Bazaar.Server.Gateway.Catalogue.Tests;

/// <summary>usage.price_stale_days follows the settings store at run time (doc 23, Price provenance).</summary>
public sealed class SettingsPriceStaleDaysTests
{
    private sealed class FakeStore : ISettingStore
    {
        public int Value { get; set; } = PriceStaleDays.Default;

        public Exception? Fail { get; set; }

        public int Reads { get; private set; }

        public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default)
        {
            Reads++;
            if (Fail is not null)
            {
                throw Fail;
            }

            return Task.FromResult((T)(object)Value);
        }

        public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SettingWriteResult> SetJsonAsync(string key, JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    [Fact]
    public async Task A_stored_value_replaces_the_config_value_after_a_refresh()
    {
        var store = new FakeStore { Value = 7 };
        var source = new SettingsPriceStaleDays(store, configured: 14, new FakeTimeProvider());

        await source.RefreshAsync(CancellationToken.None);
        Assert.Equal(7, source.Current);

        store.Value = 60;
        await source.RefreshAsync(CancellationToken.None);
        Assert.Equal(60, source.Current);
    }

    [Fact]
    public async Task A_store_holding_the_default_gives_the_config_value()
    {
        var source = new SettingsPriceStaleDays(new FakeStore(), configured: 14, new FakeTimeProvider());

        await source.RefreshAsync(CancellationToken.None);

        Assert.Equal(14, source.Current);
    }

    [Fact]
    public async Task A_failing_or_invalid_store_keeps_the_last_good_value()
    {
        var store = new FakeStore { Value = 9 };
        var source = new SettingsPriceStaleDays(store, 14, new FakeTimeProvider());
        await source.RefreshAsync(CancellationToken.None);

        store.Fail = new InvalidSettingValueException("usage.price_stale_days", "must be 1 or more.");
        await source.RefreshAsync(CancellationToken.None);

        Assert.Equal(9, source.Current);
    }

    [Fact]
    public async Task Current_starts_one_read_per_interval_and_never_waits()
    {
        var clock = new FakeTimeProvider();
        var store = new FakeStore { Value = 5 };
        var source = new SettingsPriceStaleDays(store, 14, clock, TimeSpan.FromSeconds(30));

        Assert.Equal(14, source.Current); // first call returns the seed and starts a read
        await WaitUntilAsync(() => store.Reads == 1);
        Assert.Equal(5, source.Current);
        Assert.Equal(1, store.Reads); // fresh: no new read

        clock.Advance(TimeSpan.FromSeconds(31));
        store.Value = 6;
        _ = source.Current;
        await WaitUntilAsync(() => store.Reads == 2);
        await WaitUntilAsync(() => source.Current == 6);
    }

    [Fact]
    public void The_fixed_source_rejects_a_value_below_one()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FixedPriceStaleDays(0));
        Assert.Equal(30, new FixedPriceStaleDays(30).Current);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }
}
