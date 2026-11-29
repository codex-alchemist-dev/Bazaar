using System.Net;
using System.Net.Sockets;
using Cdax.Notifications;

namespace Bazaar.Server.Notifications.UnifiedPush.Tests;

/// <summary>The address and connect guards: endpoints come from devices, so every address is checked and no redirect is followed.</summary>
public sealed class UnifiedPushAddressGuardTests
{
    private static readonly ChannelId _channelId = new("unifiedpush");

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.8.8.8")]
    [InlineData("10.0.0.5")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.1.1")]
    [InlineData("169.254.1.1")]
    [InlineData("100.64.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("224.0.0.1")]
    [InlineData("::1")]
    [InlineData("::")]
    [InlineData("fe80::1")]
    [InlineData("fec0::1")]
    [InlineData("fc00::1")]
    [InlineData("fd12:3456::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:10.1.2.3")]
    [InlineData("64:ff9b::7f00:1")]
    [InlineData("2002:7f00:1::1")]
    public void Forbidden_addresses_are_refused_in_both_families(string address)
    {
        Assert.True(UnifiedPushWakeChannel.IsForbiddenAddress(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("93.184.216.34")]
    [InlineData("172.32.0.1")]
    [InlineData("2001:4860:4860::8888")]
    [InlineData("::ffff:93.184.216.34")]
    public void Public_addresses_are_allowed(string address)
    {
        Assert.False(UnifiedPushWakeChannel.IsForbiddenAddress(IPAddress.Parse(address)));
    }

    [Fact]
    public void A_mixed_answer_keeps_only_the_public_addresses()
    {
        var allowed = UnifiedPushWakeChannel.AllowedAddresses(
        [
            IPAddress.Parse("127.0.0.1"),
            IPAddress.Parse("93.184.216.34"),
            IPAddress.Parse("fd00::1"),
            IPAddress.Parse("2001:4860:4860::8888"),
        ]);

        Assert.Equal(["93.184.216.34", "2001:4860:4860::8888"], allowed.Select(a => a.ToString()));
    }

    [Fact]
    public void An_answer_with_no_allowed_address_is_refused()
    {
        Assert.Throws<EndpointRefusedException>(() => UnifiedPushWakeChannel.AllowedAddresses([IPAddress.Loopback]));
        Assert.Throws<EndpointRefusedException>(() => UnifiedPushWakeChannel.AllowedAddresses([]));
    }

    [Fact]
    public async Task A_host_that_resolves_only_to_forbidden_addresses_never_reaches_the_connect()
    {
        var resolved = new List<string>();
        UnifiedPushWakeChannel.HostResolver resolve = (host, _) =>
        {
            resolved.Add(host);
            return ValueTask.FromResult(new[] { IPAddress.Parse("127.0.0.1") });
        };
        using var channel = new UnifiedPushWakeChannel(_channelId, new UnifiedPushOptions(), resolve);
        var request = new WakeRequest("key-1", _channelId, "https://rebind.example.test/push", new WakeKind("mention"));

        var ex = await Assert.ThrowsAsync<DeliveryFailedException>(() => channel.WakeAsync(request, CancellationToken.None));

        Assert.Equal(["rebind.example.test"], resolved);
        Assert.False(ex.Failure.Retryable);
        Assert.Equal("The UnifiedPush endpoint is not allowed.", ex.Failure.Reason);
    }

    [Fact]
    public async Task The_connect_step_refuses_before_opening_a_socket()
    {
        UnifiedPushWakeChannel.HostResolver resolve = (_, _) => ValueTask.FromResult(new[] { IPAddress.IPv6Loopback });
        await Assert.ThrowsAsync<EndpointRefusedException>(
            async () => await UnifiedPushWakeChannel.ConnectAllowedAsync(new DnsEndPoint("example.test", 443), resolve, CancellationToken.None));
    }

    [Fact]
    public void The_owned_handler_follows_no_redirects_and_uses_no_proxy()
    {
        using var handler = UnifiedPushWakeChannel.CreateHandler((_, _) => ValueTask.FromResult(Array.Empty<IPAddress>()));

        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseProxy);
        Assert.NotNull(handler.ConnectCallback);
    }

    [Fact]
    public async Task A_redirect_status_is_not_followed_and_is_refused()
    {
        var handler = new FakeHandler(() => new HttpResponseMessage(HttpStatusCode.Redirect)
        {
            Headers = { Location = new Uri("https://elsewhere.example.test/push") },
        });
        using var http = new HttpClient(handler);
        var channel = new UnifiedPushWakeChannel(_channelId, http, new UnifiedPushOptions());
        var request = new WakeRequest("key-2", _channelId, "https://push.example.test/up", new WakeKind("mention"));

        var ex = await Assert.ThrowsAsync<DeliveryFailedException>(() => channel.WakeAsync(request, CancellationToken.None));

        Assert.False(ex.Failure.Retryable);
        Assert.Single(handler.Requests);
    }
}
