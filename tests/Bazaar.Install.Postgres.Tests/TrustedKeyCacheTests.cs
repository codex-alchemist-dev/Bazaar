using System.Security.Cryptography;
using Bazaar.Install.Trust;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Install.Postgres.Tests;

public sealed class TrustedKeyCacheTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static TrustedModuleKey NewKey(string keyId) =>
        new(keyId, "publisher-1", ECDsa.Create(ECCurve.NamedCurves.nistP256), _now.AddYears(-1), _now.AddYears(1));

    [Fact]
    public void A_fresh_entry_is_served_without_reloading()
    {
        var time = new FakeTimeProvider(_now);
        var cache = new TrustedKeyCache(time, TimeSpan.FromSeconds(30));
        var loads = 0;

        var first = cache.GetOrLoad("key-1", id => { loads++; return NewKey(id); });
        var second = cache.GetOrLoad("key-1", id => { loads++; return NewKey(id); });

        Assert.Equal(1, loads);
        Assert.Same(first, second);
    }

    [Fact]
    public void An_entry_is_reloaded_once_its_ttl_has_passed()
    {
        var time = new FakeTimeProvider(_now);
        var cache = new TrustedKeyCache(time, TimeSpan.FromSeconds(30));
        var loads = 0;
        TrustedModuleKey Load(string id) { loads++; return NewKey(id); }

        cache.GetOrLoad("key-1", Load);
        time.Advance(TimeSpan.FromSeconds(29));
        cache.GetOrLoad("key-1", Load);
        Assert.Equal(1, loads);

        time.Advance(TimeSpan.FromSeconds(1));
        cache.GetOrLoad("key-1", Load);
        Assert.Equal(2, loads);
    }

    [Fact]
    public void Invalidate_forces_the_next_lookup_to_reload()
    {
        var time = new FakeTimeProvider(_now);
        var cache = new TrustedKeyCache(time, TimeSpan.FromSeconds(30));
        var loads = 0;
        TrustedModuleKey Load(string id) { loads++; return NewKey(id); }

        var before = cache.GetOrLoad("key-1", Load);
        cache.Invalidate("key-1");
        var after = cache.GetOrLoad("key-1", Load);

        Assert.Equal(2, loads);
        Assert.NotSame(before, after);
    }

    [Fact]
    public void A_miss_is_not_cached()
    {
        var time = new FakeTimeProvider(_now);
        var cache = new TrustedKeyCache(time, TimeSpan.FromSeconds(30));
        var loads = 0;

        Assert.Null(cache.GetOrLoad("key-1", _ => { loads++; return null; }));
        Assert.Null(cache.GetOrLoad("key-1", _ => { loads++; return null; }));

        Assert.Equal(2, loads);
    }

    [Fact]
    public void A_zero_or_negative_ttl_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TrustedKeyCache(TimeProvider.System, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TrustedKeyCache(TimeProvider.System, TimeSpan.FromSeconds(-1)));
    }
}
