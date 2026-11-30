using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Postgres;
using Npgsql;

namespace Bazaar.Server.Tests.Gc.Body;

/// <summary>The opened-key cache of the GC body codec: bounded, short-lived, never serves a destroyed key (fakes only, no database).</summary>
public sealed class PersonDataKeyCacheTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static byte[] Key(byte fill) => Enumerable.Repeat(fill, 32).ToArray();

    [Fact]
    public void A_stored_key_is_served_as_a_copy_until_it_expires()
    {
        var clock = new Clock();
        var cache = new PersonDataKeyCache(TimeSpan.FromSeconds(10), 8, clock);
        var id = Guid.CreateVersion7();
        cache.Set(id, Key(7));

        var first = cache.TryGet(id)!;
        Assert.Equal(Key(7), first);
        Array.Clear(first);
        Assert.Equal(Key(7), cache.TryGet(id));

        clock.Now += TimeSpan.FromSeconds(10);
        Assert.Null(cache.TryGet(id));
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void The_time_to_live_is_capped_and_zero_switches_the_cache_off()
    {
        Assert.Equal(PersonDataKeyCache.MaxTtl, new PersonDataKeyCache(TimeSpan.FromDays(1), 8).Ttl);

        var off = new PersonDataKeyCache(TimeSpan.Zero, 8);
        var id = Guid.CreateVersion7();
        off.Set(id, Key(1));
        Assert.Null(off.TryGet(id));
        Assert.Equal(0, off.Count);
    }

    [Fact]
    public void The_cache_never_grows_past_its_hard_cap_and_drops_the_entry_nearest_expiry()
    {
        var clock = new Clock();
        var cache = new PersonDataKeyCache(TimeSpan.FromSeconds(60), 3, clock);
        var ids = Enumerable.Range(0, 3).Select(_ => Guid.CreateVersion7()).ToArray();
        foreach (var id in ids)
        {
            cache.Set(id, Key(1));
            clock.Now += TimeSpan.FromSeconds(1);
        }

        var newest = Guid.CreateVersion7();
        cache.Set(newest, Key(2));

        Assert.Equal(3, cache.Count);
        Assert.Null(cache.TryGet(ids[0]));
        Assert.NotNull(cache.TryGet(ids[1]));
        Assert.NotNull(cache.TryGet(newest));

        for (var i = 0; i < 50; i++)
        {
            cache.Set(Guid.CreateVersion7(), Key(3));
        }

        Assert.Equal(3, cache.Count);
    }

    [Fact]
    public void Invalidate_and_invalidate_all_drop_entries_at_once()
    {
        var cache = new PersonDataKeyCache(TimeSpan.FromSeconds(60), 8);
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();
        cache.Set(a, Key(1));
        cache.Set(b, Key(2));

        cache.Invalidate(a);
        Assert.Null(cache.TryGet(a));
        Assert.NotNull(cache.TryGet(b));

        cache.InvalidateAll();
        Assert.Null(cache.TryGet(b));
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public async Task The_resolver_loads_once_then_serves_from_the_cache()
    {
        var cache = new PersonDataKeyCache(TimeSpan.FromSeconds(60), 8);
        var loads = 0;
        var resolver = new CachedDataKeyResolver(cache, (_, _) =>
        {
            loads++;
            return ValueTask.FromResult<byte[]?>(Key(9));
        });
        var id = Guid.CreateVersion7();

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(Key(9), await resolver.ResolveAsync(id, Ct));
        }

        Assert.Equal(1, loads);
    }

    [Fact]
    public async Task A_destroyed_key_fails_closed_after_invalidate_and_is_never_stored()
    {
        var cache = new PersonDataKeyCache(TimeSpan.FromSeconds(60), 8);
        var destroyed = false;
        var resolver = new CachedDataKeyResolver(cache, (_, _) => ValueTask.FromResult<byte[]?>(destroyed ? null : Key(5)));
        var id = Guid.CreateVersion7();

        Assert.NotNull(await resolver.ResolveAsync(id, Ct));

        // The shred is in the database, and the hook runs: the next open must not use the stale copy.
        destroyed = true;
        cache.Invalidate(id);
        Assert.Null(await resolver.ResolveAsync(id, Ct));
        Assert.Null(cache.TryGet(id));
        Assert.Null(await resolver.ResolveAsync(id, Ct));
    }

    [Fact]
    public async Task A_shred_made_elsewhere_takes_effect_when_the_entry_expires()
    {
        var clock = new Clock();
        var cache = new PersonDataKeyCache(TimeSpan.FromSeconds(15), 8, clock);
        var destroyed = false;
        var resolver = new CachedDataKeyResolver(cache, (_, _) => ValueTask.FromResult<byte[]?>(destroyed ? null : Key(5)));
        var id = Guid.CreateVersion7();

        Assert.NotNull(await resolver.ResolveAsync(id, Ct));
        destroyed = true;
        clock.Now += TimeSpan.FromSeconds(15);

        Assert.Null(await resolver.ResolveAsync(id, Ct));
    }

    [Fact]
    public async Task A_failed_load_clears_the_entry_and_is_not_swallowed()
    {
        var cache = new PersonDataKeyCache(TimeSpan.FromSeconds(60), 8);
        var fail = false;
        var resolver = new CachedDataKeyResolver(cache, (_, _) =>
            fail ? throw new InvalidOperationException("No person key exists.") : ValueTask.FromResult<byte[]?>(Key(4)));
        var id = Guid.CreateVersion7();
        await resolver.ResolveAsync(id, Ct);

        fail = true;
        cache.Invalidate(id);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await resolver.ResolveAsync(id, Ct));
        Assert.Null(cache.TryGet(id));
    }

    [Fact]
    public async Task The_erasure_tombstone_writer_clears_the_cache_before_it_does_anything_else()
    {
        var cache = new PersonDataKeyCache(TimeSpan.FromSeconds(60), 8);
        var id = Guid.CreateVersion7();
        cache.Set(id, Key(1));
        using var ds = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=bazaar");
        var writer = new PgGcErasureTombstoneWriter(ds, writer: null!, keyCache: cache);

        // No database is reachable, so the call fails after the cache was cleared.
        await Assert.ThrowsAnyAsync<Exception>(() => writer.AppendAsync(Guid.CreateVersion7(), Ct));

        Assert.Null(cache.TryGet(id));
    }
}
