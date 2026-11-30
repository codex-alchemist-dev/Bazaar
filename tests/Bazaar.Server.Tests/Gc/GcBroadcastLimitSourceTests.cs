using System.Text.Json;
using Bazaar.Server.Gc;
using Bazaar.Server.Gc.Members;
using Bazaar.Server.Gc.Mentions;
using Cdax.Settings;

namespace Bazaar.Server.Tests.Gc;

/// <summary>Reads the two broadcast settings, and falls back to owner-only when it cannot (docs/design/01 settings table).</summary>
public sealed class GcBroadcastLimitSourceTests
{
    [Fact]
    public async Task The_shipped_defaults_are_agents_rate_limited_at_two_per_hour()
    {
        var limits = await new GcBroadcastLimitSource(new StubStore()).GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new BroadcastLimits(BroadcastPolicy.OwnerAndAgentsRateLimited, 2), limits);
    }

    [Fact]
    public async Task The_operator_values_are_mapped()
    {
        var store = new StubStore { Mode = GcBroadcastMentions.OwnerOnly, Rate = 7 };

        Assert.Equal(new BroadcastLimits(BroadcastPolicy.OwnerOnly, 7), await new GcBroadcastLimitSource(store).GetAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task No_store_or_a_failing_store_means_owner_only()
    {
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(BroadcastLimits.OwnerOnly, await new GcBroadcastLimitSource(null).GetAsync(ct));
        Assert.Equal(BroadcastLimits.OwnerOnly, await new GcBroadcastLimitSource(new StubStore { Fail = true }).GetAsync(ct));
    }

    private sealed class StubStore : ISettingStore
    {
        public GcBroadcastMentions Mode { get; init; } = GcBroadcastMentions.OwnerAndAgentsRateLimited;

        public int Rate { get; init; } = 2;

        public bool Fail { get; init; }

        public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default)
        {
            if (Fail)
                throw new InvalidOperationException("store down");
            object value = key.Name == GcSettings.BroadcastMentionsKey.Name ? Mode : Rate;
            return Task.FromResult((T)value);
        }

        public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SettingWriteResult> SetJsonAsync(string key, JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
