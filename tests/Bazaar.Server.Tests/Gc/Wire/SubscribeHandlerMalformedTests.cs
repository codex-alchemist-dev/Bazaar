using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Server.Gc.Wire;
using Bazaar.Server.Wire.Connection;
using Bazaar.Server.Wire.Sync;

namespace Bazaar.Server.Tests.Gc.Wire;

/// <summary>A <c>subscribe</c> whose stream list holds a null entry is a malformed request (bad_request), not a server fault; it never reaches the engine.</summary>
public sealed class SubscribeHandlerMalformedTests
{
    private static readonly JsonWireCodec _codec = new();

    [Fact]
    public async Task A_null_stream_entry_answers_bad_request_and_never_reaches_the_session()
    {
        var session = new RecordingSession();
        var request = new Envelope(1, WireTypes.Subscribe, EnvelopeKind.Request, "r1", null, null, null, null,
            System.Text.Encoding.UTF8.GetBytes("""{"streams":[null]}"""));

        var reply = await new SubscribeHandler().HandleAsync(new WireRequestContext(new StubConnection(session), request), TestContext.Current.CancellationToken);

        Assert.False(reply.IsOk);
        Assert.Equal(WireErrorCodes.BadRequest, reply.Error!.Code);
        Assert.Equal(0, session.Calls);
    }

    private sealed class RecordingSession : ISubscriptionSession
    {
        public int Calls { get; private set; }

        public IReadOnlyCollection<string> Streams => [];

        public Task<SubscribeOutcome> SubscribeAsync(Subscribe request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new SubscribeOutcome(new SubscribeResult([]), []));
        }

        public void Unsubscribe(IEnumerable<string> streams)
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class StubConnection(ISubscriptionSession session) : IWireConnection
    {
        public Guid ConnectionId => Guid.Empty;

        public PrincipalRef Principal => new(Guid.Empty, "human");

        public string DeviceId => "stub";

        public string DeviceClass => "test";

        public IWireCodec Codec => _codec;

        public IReadOnlyList<StreamCursor> HelloCursors => [];

        public ISubscriptionSession? Subscriptions => session;

        public CancellationToken Closed => CancellationToken.None;

        public bool TryEnqueueEvent(Envelope envelope) => true;

        public bool TryEnqueueLagged(Lagged lagged) => true;

        public ValueTask CloseAsync(int closeCode, string reason) => ValueTask.CompletedTask;
    }
}
