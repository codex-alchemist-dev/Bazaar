using System.Net;

namespace Bazaar.Server.Watchdog.Tests;

/// <summary>The out-of-process kick port (doc 75 sections 5.2 and 8): loopback only, token scoped to one instance, fail closed.</summary>
public sealed class KickIngressTests
{
    private sealed class FixedToken(string token, string service, string instance) : IKickTokenValidator
    {
        public bool IsValid(string candidate, string serviceId, string instanceId) =>
            candidate == token && serviceId == service && instanceId == instance;
    }

    private static (WatchdogFixture Fixture, KickIngress Ingress) Make(IKickTokenValidator tokens)
    {
        var f = new WatchdogFixture();
        f.Register("freellmapi", "gateway");
        return (f, new KickIngress(f.Registry, f.Registry, tokens));
    }

    private static KickRequest Request(string? token = "t1", string service = "freellmapi", string instance = "i1", IPAddress? from = null) =>
        new(service, instance, "0.1.0", token, from ?? IPAddress.Loopback);

    [Fact]
    public void A_valid_loopback_kick_with_its_own_token_is_accepted()
    {
        var (f, ingress) = Make(new FixedToken("t1", "freellmapi", "i1"));

        Assert.Equal(KickOutcome.Accepted, ingress.Submit(Request()));

        Assert.Equal(Liveness.Alive, f.State("freellmapi").Liveness);
    }

    [Fact]
    public void The_default_validator_denies_everything()
    {
        var (_, ingress) = Make(new DenyAllKickTokenValidator());

        Assert.Equal(KickOutcome.Unauthorized, ingress.Submit(Request()));
    }

    [Fact]
    public void A_token_for_another_instance_is_rejected_and_records_nothing()
    {
        var (f, ingress) = Make(new FixedToken("t1", "freellmapi", "i1"));

        Assert.Equal(KickOutcome.Unauthorized, ingress.Submit(Request(instance: "i2")));

        Assert.Equal(Liveness.Unseen, f.State("freellmapi", "i2").Liveness);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void A_missing_token_is_unauthorized(string? token)
    {
        var (_, ingress) = Make(new FixedToken("t1", "freellmapi", "i1"));

        Assert.Equal(KickOutcome.Unauthorized, ingress.Submit(Request(token)));
    }

    [Theory]
    [InlineData("192.0.2.10")]
    [InlineData("10.0.0.5")]
    [InlineData("::1", true)]
    public void Only_loopback_callers_are_accepted(string address, bool loopback = false)
    {
        var (_, ingress) = Make(new FixedToken("t1", "freellmapi", "i1"));

        var outcome = ingress.Submit(Request(from: IPAddress.Parse(address)));

        Assert.Equal(loopback ? KickOutcome.Accepted : KickOutcome.NotLoopback, outcome);
    }

    [Fact]
    public void An_ipv4_mapped_loopback_address_counts_as_loopback_and_a_missing_address_does_not()
    {
        var (_, ingress) = Make(new FixedToken("t1", "freellmapi", "i1"));

        Assert.Equal(KickOutcome.Accepted, ingress.Submit(Request(from: IPAddress.Loopback.MapToIPv6())));
        Assert.Equal(KickOutcome.NotLoopback, ingress.Submit(Request() with { RemoteAddress = null }));
    }

    [Theory]
    [InlineData("", "i1")]
    [InlineData("freellmapi", "")]
    [InlineData("freellmapi", "bad\nid")]
    public void A_malformed_field_is_invalid(string service, string instance)
    {
        var (_, ingress) = Make(new FixedToken("t1", service, instance));

        Assert.Equal(KickOutcome.Invalid, ingress.Submit(Request(service: service, instance: instance)));
    }

    [Fact]
    public void An_unregistered_service_is_refused_even_with_a_valid_token()
    {
        var (_, ingress) = Make(new FixedToken("t1", "ghost", "i1"));

        Assert.Equal(KickOutcome.UnknownService, ingress.Submit(Request(service: "ghost")));
    }
}
