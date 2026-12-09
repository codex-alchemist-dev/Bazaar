using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Rollout.Tests;

public class RolloutOfferFilterTests
{
    private static readonly string[] _ringWords = ["canary", "early", "broad"];

    private const string _version = "0.2.0";
    private const string _id = "stable:0.2.0";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeStore _store = new();
    private readonly FakeMembership _membership = new();

    private RolloutOfferFilter Filter(RolloutOptions? options = null) => new(_store, _membership, options ?? new RolloutOptions(), NullLogger<RolloutOfferFilter>.Instance);

    private async Task SeedAsync(string status, string ring)
    {
        string? reason = status == RolloutStatuses.Halted ? "halted:test" : null;
        await _store.TryInsertAsync(new RolloutRecord(_id, _version, "stable", ring, status, DateTimeOffset.UnixEpoch, reason, "{}", null, false, 1), Ct);
    }

    [Fact]
    public async Task A_halted_build_is_never_offered_to_anyone()
    {
        await SeedAsync(RolloutStatuses.Halted, "broad");

        OfferDecision decision = await Filter(new RolloutOptions { CanaryInstalls = new HashSet<string>(["owner-pc"]) }).DecideAsync("owner-pc", "stable", _version, Ct);

        Assert.Equal(new OfferDecision(false, OfferReasons.Halted), decision);
    }

    [Fact]
    public async Task A_rolling_build_goes_only_to_installs_inside_its_current_ring()
    {
        await SeedAsync(RolloutStatuses.Rolling, "early");
        _membership.Rings["a-canary"] = "canary";
        _membership.Rings["an-early"] = "early";
        _membership.Rings["a-broad"] = "broad";

        Assert.Equal(new OfferDecision(true, OfferReasons.InRing), await Filter().DecideAsync("a-canary", "stable", _version, Ct));
        Assert.Equal(new OfferDecision(true, OfferReasons.InRing), await Filter().DecideAsync("an-early", "stable", _version, Ct));
        Assert.Equal(new OfferDecision(false, OfferReasons.NotInRing), await Filter().DecideAsync("a-broad", "stable", _version, Ct));
    }

    [Fact]
    public async Task The_owners_canary_list_is_offered_the_build_and_the_early_list_waits_for_the_early_ring()
    {
        RolloutOptions options = new() { CanaryInstalls = new HashSet<string>(["owner-pc"]), EarlyInstalls = new HashSet<string>(["friend-1"]) };
        await SeedAsync(RolloutStatuses.Rolling, "canary");
        _membership.Rings["friend-1"] = "broad";

        Assert.True((await Filter(options).DecideAsync("owner-pc", "stable", _version, Ct)).Offered);
        Assert.False((await Filter(options).DecideAsync("friend-1", "stable", _version, Ct)).Offered);

        RolloutRecord row = _store.Row(_id);
        await _store.TryReplaceAsync(row with { Ring = "early" }, row.Revision, Ct);
        Assert.True((await Filter(options).DecideAsync("friend-1", "stable", _version, Ct)).Offered);
    }

    [Fact]
    public async Task A_proposed_build_is_not_offered_and_a_complete_one_goes_to_everyone_on_the_channel()
    {
        await SeedAsync(RolloutStatuses.Candidate, "canary");
        Assert.Equal(OfferReasons.NotRolling, (await Filter().DecideAsync("any", "stable", _version, Ct)).Reason);

        RolloutRecord row = _store.Row(_id);
        await _store.TryReplaceAsync(row with { Status = RolloutStatuses.Complete, Ring = "broad" }, row.Revision, Ct);
        Assert.Equal(new OfferDecision(true, OfferReasons.Complete), await Filter().DecideAsync("any", "stable", _version, Ct));
    }

    [Fact]
    public async Task A_build_with_no_record_is_served_unless_the_operator_requires_one()
    {
        Assert.Equal(new OfferDecision(true, OfferReasons.Unmanaged), await Filter().DecideAsync("any", "stable", "0.9.0", Ct));
        Assert.Equal(new OfferDecision(false, OfferReasons.RecordRequired), await Filter(new RolloutOptions { RequireRecord = true }).DecideAsync("any", "stable", "0.9.0", Ct));
    }

    [Fact]
    public async Task A_store_failure_or_a_bad_request_refuses_the_offer()
    {
        _store.Down = true;
        Assert.Equal(new OfferDecision(false, OfferReasons.StoreUnavailable), await Filter().DecideAsync("any", "stable", _version, Ct));
        _store.Down = false;
        Assert.False((await Filter().DecideAsync("", "stable", _version, Ct)).Offered);
        Assert.False((await Filter().DecideAsync("any", "alpha", _version, Ct)).Offered);
    }

    [Fact]
    public void The_shipped_membership_is_kodos_assigner_one_ring_per_install_and_release()
    {
        KodoRingMembership membership = new(new RolloutOptions());
        string[] installs = [.. Enumerable.Range(0, 4000).Select(i => "install-" + i)];

        string[] rings = [.. installs.Select(i => membership.RingFor("stable:0.2.0", i))];

        Assert.Equal(rings, installs.Select(i => membership.RingFor("stable:0.2.0", i)));
        Assert.All(rings, r => Assert.Contains(r, _ringWords));
        Assert.InRange(rings.Count(r => r == "canary"), 40, 220);
        Assert.NotEqual(rings, installs.Select(i => membership.RingFor("stable:0.3.0", i)));
    }
}
