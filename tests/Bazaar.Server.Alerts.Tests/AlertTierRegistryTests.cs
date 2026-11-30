using Bazaar.Server.Alerts;

namespace Bazaar.Server.Alerts.Tests;

public sealed class AlertTierRegistryTests
{
    private static AlertTier Tier(string k, int r) => new(k, r, k, $"Bazaar.brush.alert.{k}");

    [Fact]
    public void Default_is_green_yellow_red_with_red_on_top()
    {
        var d = AlertTierRegistry.Default;
        Assert.Equal(["green", "yellow", "red"], d.Tiers.Select(t => t.Key));
        Assert.True(d.IsTop("red"));
        Assert.False(d.IsTop("yellow"));
    }

    [Fact]
    public void Tiers_are_ordered_by_rank_whatever_the_input_order() =>
        Assert.Equal("c", new AlertTierRegistry([Tier("c", 9), Tier("a", 1), Tier("b", 5)]).Top.Key);

    [Fact]
    public void Fewer_than_two_or_more_than_six_tiers_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new AlertTierRegistry([Tier("a", 1)]));
        Assert.Throws<ArgumentException>(() => new AlertTierRegistry(Enumerable.Range(1, 7).Select(i => Tier($"t{i}", i))));
        _ = new AlertTierRegistry(Enumerable.Range(1, 6).Select(i => Tier($"t{i}", i)));
    }

    [Fact]
    public void Duplicate_keys_or_ranks_are_refused()
    {
        Assert.Throws<ArgumentException>(() => new AlertTierRegistry([Tier("a", 1), Tier("a", 2)]));
        Assert.Throws<ArgumentException>(() => new AlertTierRegistry([Tier("a", 1), Tier("b", 1)]));
    }

    [Fact]
    public void Unknown_key_throws() => Assert.Throws<AlertRuleException>(() => AlertTierRegistry.Default.Get("blue"));
}
