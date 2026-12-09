using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.OfflineSync.Tests;

public sealed class ConfiguredSafetyKeyPolicyTests
{
    [Theory]
    [InlineData("notifications.quiet_hours", true)]
    [InlineData("security.pin", true)]
    [InlineData("privacy.share", true)]
    [InlineData("theme", false)]
    [InlineData("notificationsx", false)]
    public void Shipped_floor_matches_by_prefix(string key, bool expected) =>
        Assert.Equal(expected, new ConfiguredSafetyKeyPolicy().IsSafetyRelevant(key));

    [Fact]
    public void Operator_patterns_add_and_never_remove()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:OfflineSync:SafetyKeys:0"] = "budget.cap",
            ["Bazaar:OfflineSync:SafetyKeys:1"] = "agents.*",
        }).Build();

        var policy = ConfiguredSafetyKeyPolicy.From(config);

        Assert.True(policy.IsSafetyRelevant("budget.cap"));
        Assert.False(policy.IsSafetyRelevant("budget.capx"));
        Assert.True(policy.IsSafetyRelevant("agents.model"));
        Assert.True(policy.IsSafetyRelevant("notifications.rules"));
    }

    [Fact]
    public void Component_registers_the_policy_so_the_preference_rule_appears()
    {
        var services = new ServiceCollection();
        new OfflineSyncComponent().AddServices(services, new ConfigurationBuilder().Build());
        services.AddSingleton<Bazaar.Server.OfflineSync.Rules.IReviewSink>(new NullSink());
        services.AddSingleton<Bazaar.Server.OfflineSync.Rules.ILastWriterWinsState>(new Bazaar.Server.OfflineSync.Rules.InMemoryLastWriterWinsState());
        using var sp = services.BuildServiceProvider();

        Assert.Contains(Bazaar.OfflineSync.OfflineDataClass.Preference, Bazaar.Server.OfflineSync.Rules.OfflineMergeRuleSources.ResolveAll(sp).Select(r => r.DataClass));
    }

    private sealed class NullSink : Bazaar.Server.OfflineSync.Rules.IReviewSink
    {
        public ValueTask OpenAsync(Bazaar.Server.OfflineSync.Rules.ReviewItem item, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }
}
