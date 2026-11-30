using System.Threading.Channels;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Push.Wire.Tests;

public class PushWireTests
{
    private sealed class FakeStream : IWakeFeed
    {
        public Channel<WireGcMessage> Channel { get; } = System.Threading.Channels.Channel.CreateUnbounded<WireGcMessage>();

        public int ConnectionCount { get; set; } = 1;

        public List<string> Subscribed { get; } = [];

        public IReadOnlyList<string> FollowedStreams { get; init; } = ["gc:a", "gc:b"];

        public System.Threading.Channels.ChannelReader<WireGcMessage> Messages => Channel.Reader;

        public Task SubscribeAsync(string stream, CancellationToken cancellationToken)
        {
            Subscribed.Add(stream);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeNotifier : ILocalNotifier
    {
        public List<WakeKind> Shown { get; } = [];

        public Task ShowAsync(WakeKind kind, CancellationToken ct)
        {
            Shown.Add(kind);
            return Task.CompletedTask;
        }
    }

    private static WireGcMessage Msg(long n) =>
        new(Guid.NewGuid(), n, n, Guid.NewGuid(), Guid.NewGuid(), "hello", DateTimeOffset.UnixEpoch, false, [], null);

    [Fact]
    public async Task A_bare_wake_fetches_over_the_connection_and_notifies_with_fixed_text()
    {
        var stream = new FakeStream();
        stream.Channel.Writer.TryWrite(Msg(1));
        stream.Channel.Writer.TryWrite(Msg(2));
        var notifier = new FakeNotifier();
        var handler = new BareWakeHandler(new WireWakeFetcher(stream, TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(100)), notifier);

        var outcome = await handler.HandleAsync("mention", CancellationToken.None);

        Assert.Equal(WakeOutcome.Notified, outcome);
        Assert.Equal([WakeKind.Mention], notifier.Shown);
        Assert.Equal(["gc:a", "gc:b"], stream.Subscribed);
    }

    [Fact]
    public async Task A_wake_with_nothing_new_shows_nothing()
    {
        var notifier = new FakeNotifier();
        var handler = new BareWakeHandler(new WireWakeFetcher(new FakeStream(), TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(50)), notifier);

        Assert.Equal(WakeOutcome.NothingNew, await handler.HandleAsync("dm", CancellationToken.None));
        Assert.Empty(notifier.Shown);
    }

    [Fact]
    public async Task A_connection_that_never_opens_fails_the_wake_and_shows_nothing()
    {
        var notifier = new FakeNotifier();
        var stream = new FakeStream { ConnectionCount = 0 };
        var handler = new BareWakeHandler(new WireWakeFetcher(stream, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(50)), notifier);

        Assert.Equal(WakeOutcome.Failed, await handler.HandleAsync("mention", CancellationToken.None));
        Assert.Empty(notifier.Shown);
    }

    private sealed class Provider(string token) : IPushProvider
    {
        public string Token { get; set; } = token;

        public string Name => "fcm";

        public Task<string> RegisterAsync(CancellationToken ct) =>
            Token.Length == 0 ? throw new InvalidOperationException("none") : Task.FromResult(Token);
    }

    private sealed class Sink : IPushRegistrationSink
    {
        public List<(string Provider, string Token)> Sent { get; } = [];

        public Task SendAsync(string provider, string token, CancellationToken ct)
        {
            Sent.Add((provider, token));
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Registration_waits_for_sign_in_and_resends_only_on_a_new_token()
    {
        var provider = new Provider("t1");
        var sink = new Sink();
        var signedIn = false;
        var registrar = new PushRegistrar(provider, sink, () => signedIn);

        Assert.False(await registrar.RegisterAsync(CancellationToken.None));
        signedIn = true;
        Assert.True(await registrar.RegisterAsync(CancellationToken.None));
        Assert.False(await registrar.RegisterAsync(CancellationToken.None));
        provider.Token = "t2";
        Assert.True(await registrar.RegisterAsync(CancellationToken.None));
        Assert.Equal([("fcm", "t1"), ("fcm", "t2")], sink.Sent);
    }

    [Fact]
    public async Task A_provider_with_no_address_sends_nothing()
    {
        var sink = new Sink();
        var registrar = new PushRegistrar(new Provider(""), sink, () => true);

        Assert.False(await registrar.RegisterAsync(CancellationToken.None));
        Assert.Empty(sink.Sent);
    }
}
