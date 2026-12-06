using System.Data.Common;
using Bazaar.Contracts.Gc;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Mentions;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Gc.Wire;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Wire.Connection;
using Bazaar.Server.Wire.Sync;

namespace Bazaar.Server.Tests.Gc.Wire;

/// <summary>gc.send structured mention spans (wire 1.4, doc 01 "Mentions"), over in-memory fakes (no Postgres).</summary>
public sealed class GcSendMentionSpanTests
{
    private static readonly JsonWireCodec _codec = new();
    private static readonly Guid _gc = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid _author = Guid.Parse("00000000-0000-0000-0000-0000000000b1");
    private static readonly Guid _bob = Guid.Parse("00000000-0000-0000-0000-0000000000b2");
    private static readonly Guid _stranger = Guid.Parse("00000000-0000-0000-0000-0000000000b3");

    [Fact]
    public async Task Valid_spans_derive_the_mentions_and_the_inbox_rows()
    {
        var h = new Harness();
        var reply = await h.SendAsync("hi @bob there", spans: [new WireMentionSpan(3, 4, _bob)]);

        Assert.True(reply.IsOk);
        Assert.Equal([_bob], h.Writer.Last!.Mentions);
        Assert.Equal(_bob, Assert.Single(h.Inbox.Rows).PrincipalId);
    }

    [Fact]
    public async Task Invalid_spans_are_dropped_and_the_send_still_succeeds()
    {
        var h = new Harness();
        WireMentionSpan[] spans =
        [
            new(0, 4, _bob),        // slice "hi @" does not start with '@'
            new(3, 99, _bob),       // out of range
            new(3, 4, _stranger),   // not a member
            new(-1, 2, _bob),       // negative start
        ];
        var reply = await h.SendAsync("hi @bob there", spans: spans);

        Assert.True(reply.IsOk);
        Assert.Empty(h.Writer.Last!.Mentions!);
        Assert.Empty(h.Inbox.Rows);
    }

    [Fact]
    public async Task Overlapping_spans_keep_the_first_and_offsets_count_utf16_units()
    {
        var h = new Harness();
        // The emoji is two UTF-16 units, so "@bob" starts at 3, not 2.
        const string text = "\U0001F600 @bob";
        var reply = await h.SendAsync(text, spans: [new WireMentionSpan(3, 4, _bob), new WireMentionSpan(4, 3, _author)]);

        Assert.True(reply.IsOk);
        Assert.Equal([_bob], h.Writer.Last!.Mentions);
    }

    [Fact]
    public async Task Spans_win_over_the_id_list_and_without_spans_the_id_behaviour_is_unchanged()
    {
        var h = new Harness();
        await h.SendAsync("hi @bob", mentions: [_stranger], spans: [new WireMentionSpan(3, 4, _bob)], requestId: "r1");
        Assert.Equal([_bob], h.Writer.Last!.Mentions);

        var ids = await h.SendAsync("hi", mentions: [_bob], requestId: "r2");
        Assert.True(ids.IsOk);
        Assert.Equal([_bob], h.Writer.Last!.Mentions);

        var refused = await h.SendAsync("hi", mentions: [_stranger], requestId: "r3");
        Assert.False(refused.IsOk);
    }

    private sealed class Harness
    {
        public FakeWriter Writer { get; } = new();

        public FakeInbox Inbox { get; } = new();

        public async Task<WireReply> SendAsync(string text, IReadOnlyList<Guid>? mentions = null, IReadOnlyList<WireMentionSpan>? spans = null, string requestId = "req-1")
        {
            var handler = new GcSendHandler(Writer, new PlaintextGcBodyCodec(), new FakeAccess(), Inbox);
            var connection = new FakeConnection(new PrincipalRef(_author, "human"));
            var context = new WireRequestContext(connection, new Envelope(1, WireTypes.GcSend, EnvelopeKind.Request, requestId, null, null, null, null,
                _codec.EncodePayload(new GcSend(_gc, text, mentions, null, spans))));
            return await handler.HandleAsync(context, TestContext.Current.CancellationToken);
        }
    }

    private sealed class FakeWriter : IGcLogWriter
    {
        public AppendRequest? Last { get; private set; }

        public Task<AppendResult> AppendAsync(AppendRequest request, CancellationToken ct)
        {
            Last = request;
            return Task.FromResult(new AppendResult(_gc, 7, Guid.NewGuid(), false, DateTimeOffset.UnixEpoch));
        }

        public Task<IReadOnlyList<AppendResult>> AppendManyAsync(IReadOnlyList<AppendRequest> requests, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class FakeAccess : IGcWriteAccess
    {
        public ValueTask<bool> CanWriteAsync(Guid gcId, GcPrincipal writer, CancellationToken ct) => ValueTask.FromResult(true);

        public Task<HashSet<Guid>> LoadActiveMemberIdsAsync(Guid gcId, CancellationToken ct) =>
            Task.FromResult(new HashSet<Guid> { _author, _bob });
    }

    private sealed class FakeInbox : IInboxRowWriter
    {
        public List<InboxRow> Rows { get; } = [];

        public Task<int> WriteAsync(IReadOnlyList<InboxRow> rows, CancellationToken ct = default)
        {
            Rows.AddRange(rows);
            return Task.FromResult(rows.Count);
        }

        public Task<int> WriteAsync(DbTransaction tx, IReadOnlyList<InboxRow> rows, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeConnection(PrincipalRef principal) : IWireConnection
    {
        public Guid ConnectionId { get; } = Guid.NewGuid();

        public PrincipalRef Principal => principal;

        public string DeviceId => "test-device";

        public string DeviceClass => "test";

        public IWireCodec Codec => _codec;

        public IReadOnlyList<StreamCursor> HelloCursors => [];

        public ISubscriptionSession? Subscriptions => null;

        public CancellationToken Closed => CancellationToken.None;

        public bool TryEnqueueEvent(Envelope envelope) => true;

        public bool TryEnqueueLagged(Lagged lagged) => true;

        public ValueTask CloseAsync(int closeCode, string reason) => ValueTask.CompletedTask;
    }
}
