using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Conduit.Tests.Exposure;

public sealed class ExposureStateTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static ConduitOffer Offer(ConduitScope scope, DateTimeOffset? expires = null) =>
        new("m", scope, new Uri("wss://host.example/ws"), "sha256:00", expires, RequiresRelay: scope == ConduitScope.Relay, Verified: true);

    [Theory]
    [InlineData(ConduitScope.Loopback, ExposureLevel.Private)]
    [InlineData(ConduitScope.Lan, ExposureLevel.Private)]
    [InlineData(ConduitScope.Overlay, ExposureLevel.Private)]
    [InlineData(ConduitScope.Internet, ExposureLevel.Public)]
    [InlineData(ConduitScope.Relay, ExposureLevel.Public)]
    [InlineData(ConduitScope.Onion, ExposureLevel.Public)]
    [InlineData(ConduitScope.PeerToPeer, ExposureLevel.Public)]
    public void A_single_offer_maps_by_scope(ConduitScope scope, ExposureLevel expected) =>
        Assert.Equal(expected, ExposureDerivation.FromOffers([Offer(scope)], _now));

    [Fact]
    public void No_offers_is_private_and_any_public_offer_makes_it_public()
    {
        Assert.Equal(ExposureLevel.Private, ExposureDerivation.FromOffers([], _now));
        Assert.Equal(ExposureLevel.Public, ExposureDerivation.FromOffers([Offer(ConduitScope.Lan), Offer(ConduitScope.Internet)], _now));
    }

    [Fact]
    public void An_expired_public_offer_is_not_live()
    {
        Assert.Equal(ExposureLevel.Private, ExposureDerivation.FromOffers([Offer(ConduitScope.Internet, _now.AddSeconds(-1))], _now));
        Assert.Equal(ExposureLevel.Public, ExposureDerivation.FromOffers([Offer(ConduitScope.Internet, _now.AddMinutes(5))], _now));
    }

    [Fact]
    public void The_level_is_ordered_so_a_floor_can_only_rise_with_exposure() =>
        Assert.True(ExposureLevel.Public > ExposureLevel.Private);

    [Fact]
    public void Changed_is_raised_once_per_move_and_never_for_the_same_level()
    {
        var offers = new List<ConduitOffer> { Offer(ConduitScope.Lan) };
        var state = new OfferExposureState(() => offers, new FakeTimeProvider(_now));
        var seen = new List<(ExposureLevel Previous, ExposureLevel Current)>();
        state.Changed += (_, e) => seen.Add((e.Previous, e.Current));

        Assert.Equal(ExposureLevel.Private, state.Refresh());
        offers.Add(Offer(ConduitScope.Relay));
        Assert.Equal(ExposureLevel.Public, state.Current);
        _ = state.Refresh();
        _ = state.Refresh();
        offers.Clear();
        _ = state.Refresh();

        Assert.Equal([(ExposureLevel.Private, ExposureLevel.Public), (ExposureLevel.Public, ExposureLevel.Private)], seen);
    }
}
