using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;

namespace Bazaar.Server.Security.Tests.Policy;

/// <summary>The non-counting probe gives the same decision as Evaluate and never touches a quota.</summary>
public class ProbeTests
{
    private static readonly ToolCapability _search = new(
        "search.web",
        ToolTier.Autonomous,
        CapabilityClass.Read,
        SessionRoles.Actor,
        new RateRule(1, TimeSpan.FromMinutes(1)));

    private sealed class CountingRateStore : IRateBucketStore
    {
        public List<string> Keys { get; } = [];

        public RateCheck TryConsume(string key, RateRule rule, DateTimeOffset now)
        {
            Keys.Add(key);
            return new RateCheck(false, 0);
        }
    }

    [Fact]
    public void Probing_never_touches_the_quota_store()
    {
        var store = new CountingRateStore();
        var engine = new ToolPolicyEngine(CapabilityRegistry.Create([_search]), store, PolicyOptions.Default);

        _ = engine.Probe(PolicyFixtures.Context("search.web", now: PolicyFixtures._now));
        _ = engine.Probe(PolicyFixtures.Context("search.web", now: PolicyFixtures._now));

        Assert.Empty(store.Keys);
    }

    [Fact]
    public void A_probe_reports_allow_even_when_the_quota_is_spent_and_the_next_call_is_still_refused()
    {
        var store = new InMemoryRateBucketStore();
        var engine = new ToolPolicyEngine(CapabilityRegistry.Create([_search]), store, PolicyOptions.Default);
        Assert.Equal(PolicyOutcome.Allow, engine.Evaluate(PolicyFixtures.Context("search.web", now: PolicyFixtures._now)).Outcome);

        var probe = engine.Probe(PolicyFixtures.Context("search.web", now: PolicyFixtures._now.AddSeconds(5)));
        var real = engine.Evaluate(PolicyFixtures.Context("search.web", now: PolicyFixtures._now.AddSeconds(5)));

        Assert.Equal(PolicyOutcome.Allow, probe.Outcome);
        Assert.Equal(PolicyOutcome.Deny, real.Outcome);
        Assert.Equal(PolicyReason.RateLimited, real.Reason);
    }

    [Fact]
    public void A_probe_gives_the_same_refusal_as_evaluate_for_an_unknown_tool()
    {
        var engine = new ToolPolicyEngine(CapabilityRegistry.Create([_search]), new InMemoryRateBucketStore(), PolicyOptions.Default);

        var decision = engine.Probe(PolicyFixtures.Context("no.such.tool", now: PolicyFixtures._now));

        Assert.Equal(new PolicyDecision(PolicyOutcome.Deny, PolicyReason.UnknownTool), decision);
    }
}
