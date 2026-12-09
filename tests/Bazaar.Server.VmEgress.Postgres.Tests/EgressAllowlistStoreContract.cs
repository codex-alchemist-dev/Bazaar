using System.Collections.Immutable;
using System.Net;

namespace Bazaar.Server.VmEgress.Postgres.Tests;

/// <summary>
/// Behaviour every <see cref="IEgressAllowlistStore"/> must have. Each concrete test class opens a fresh store, so the in-memory fake and the
/// Postgres store run the same cases (doc 16, "Durable allowlist store", contract tests).
/// </summary>
public abstract class EgressAllowlistStoreContract : IAsyncLifetime
{
    protected IEgressAllowlistStore Store { get; private set; } = null!;

    /// <summary>Opens a fresh, empty store for one test.</summary>
    protected abstract Task<IEgressAllowlistStore> OpenAsync(CancellationToken ct);

    /// <summary>Releases what <see cref="OpenAsync"/> took. Default: nothing.</summary>
    protected virtual ValueTask CloseAsync() => ValueTask.CompletedTask;

    public async ValueTask InitializeAsync() => Store = await OpenAsync(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync()
    {
        await CloseAsync();
        GC.SuppressFinalize(this);
    }

    private static EgressRules Rules(params string[] destinations) =>
        new(ImmutableArray.Create(destinations), IPAddress.Parse("10.0.0.5"), 8443);

    [Fact]
    public async Task Get_is_null_when_no_rules_were_saved()
    {
        Assert.Null(await Store.GetAsync("agent-a", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Save_then_get_round_trips_destinations_in_order_and_the_proxy()
    {
        var rules = Rules("example.com", "*.pypi.org:443", "192.0.2.7");
        await Store.SaveAsync("agent-a", rules, TestContext.Current.CancellationToken);

        var read = await Store.GetAsync("agent-a", TestContext.Current.CancellationToken);

        Assert.NotNull(read);
        Assert.Equal(rules.AllowedDestinations, read.AllowedDestinations);
        Assert.Equal(rules.ProxyAddress, read.ProxyAddress);
        Assert.Equal(rules.ProxyPort, read.ProxyPort);
    }

    [Fact]
    public async Task Save_replaces_the_previous_rules_for_that_agent_only()
    {
        await Store.SaveAsync("agent-a", Rules("first.example"), TestContext.Current.CancellationToken);
        await Store.SaveAsync("agent-b", Rules("other.example"), TestContext.Current.CancellationToken);
        await Store.SaveAsync("agent-a", Rules("second.example"), TestContext.Current.CancellationToken);

        var a = await Store.GetAsync("agent-a", TestContext.Current.CancellationToken);
        var b = await Store.GetAsync("agent-b", TestContext.Current.CancellationToken);

        Assert.Equal(["second.example"], a!.AllowedDestinations);
        Assert.Equal(["other.example"], b!.AllowedDestinations);
    }

    [Fact]
    public async Task A_new_agent_is_not_blocked_and_has_epoch_zero()
    {
        Assert.False(await Store.IsBlockedAsync("agent-a", TestContext.Current.CancellationToken));
        Assert.Equal(0L, await Store.GetBlockEpochAsync("agent-a", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Every_block_raises_the_epoch_and_sets_the_flag()
    {
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(1L, await Store.BlockAsync("agent-a", ct));
        Assert.Equal(2L, await Store.BlockAsync("agent-a", ct));
        Assert.Equal(2L, await Store.GetBlockEpochAsync("agent-a", ct));
        Assert.True(await Store.IsBlockedAsync("agent-a", ct));
    }

    [Fact]
    public async Task Release_clears_the_flag_only_at_the_matching_epoch()
    {
        var ct = TestContext.Current.CancellationToken;
        var epoch = await Store.BlockAsync("agent-a", ct);

        Assert.False(await Store.TryReleaseBlockAsync("agent-a", epoch - 1, ct));
        Assert.True(await Store.IsBlockedAsync("agent-a", ct));

        Assert.True(await Store.TryReleaseBlockAsync("agent-a", epoch, ct));
        Assert.False(await Store.IsBlockedAsync("agent-a", ct));
        Assert.Equal(epoch, await Store.GetBlockEpochAsync("agent-a", ct));
    }

    [Fact]
    public async Task Release_after_a_newer_block_returns_false_and_the_block_stands()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = await Store.BlockAsync("agent-a", ct);
        var second = await Store.BlockAsync("agent-a", ct);

        Assert.False(await Store.TryReleaseBlockAsync("agent-a", first, ct));
        Assert.True(await Store.IsBlockedAsync("agent-a", ct));
        Assert.True(await Store.TryReleaseBlockAsync("agent-a", second, ct));
    }

    [Fact]
    public async Task Release_when_not_blocked_returns_false()
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.False(await Store.TryReleaseBlockAsync("agent-a", 0, ct));
        var epoch = await Store.BlockAsync("agent-a", ct);
        Assert.True(await Store.TryReleaseBlockAsync("agent-a", epoch, ct));
        Assert.False(await Store.TryReleaseBlockAsync("agent-a", epoch, ct));
    }
}
