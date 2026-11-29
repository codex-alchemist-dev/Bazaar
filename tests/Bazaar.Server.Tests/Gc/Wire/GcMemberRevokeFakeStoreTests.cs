using Bazaar.Contracts.Gc;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Server.Gc.Members;
using Bazaar.Server.Gc.Model;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Gc.Wire;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Tests.Wire.Sync;
using Bazaar.Server.Wire.Connection;
using Bazaar.Server.Wire.Sync;

namespace Bazaar.Server.Tests.Gc.Wire;

/// <summary>
/// gc.member.remove closes the removed member's open stream and bars a reconnect, over in-memory fakes (no Postgres, no Docker).
/// The Postgres-backed twin lives in <see cref="GcWireGlueTests"/>.
/// </summary>
public sealed class GcMemberRevokeFakeStoreTests
{
    private static readonly JsonWireCodec _codec = new();
    private static readonly Guid _stayer = Guid.Parse("00000000-0000-0000-0000-0000000000c1");

    [Fact]
    public async Task A_removed_member_loses_the_open_stream_and_cannot_reconnect_while_a_remaining_member_keeps_it()
    {
        using var h = new SyncHarness();
        h.Log.AddMember(_stayer, SyncHarness.Gc);
        using var leaver = h.Connect(SyncHarness.Alice);
        using var stayer = h.Connect(_stayer);
        Assert.Equal(SubscribeStatuses.Ok, (await leaver.SubscribeAsync()).Results.Single().Status);
        Assert.Equal(SubscribeStatuses.Ok, (await stayer.SubscribeAsync()).Results.Single().Status);

        var store = new FakeMembershipStore(h.Log, SyncHarness.Gc, SyncHarness.Alice, _stayer);
        var handler = new GcMemberRemoveHandler(store, store, store, h.Dispatcher, h.Log);
        var reply = await handler.HandleAsync(
            Context(new FakeConnection(new PrincipalRef(SyncHarness.Alice, "human")), new GcMemberRemove(SyncHarness.Gc, SyncHarness.Alice)),
            TestContext.Current.CancellationToken);
        Assert.True(reply.IsOk);

        // The removed member's stream is closed with stream.revoked and no later message reaches it.
        await leaver.WaitAsync(() => leaver.Of(WireTypes.StreamRevoked).Count == 1);
        Assert.Empty(leaver.Session.Streams);
        h.Log.Append(SyncHarness.Gc, "after the removal");
        await stayer.WaitAsync(() => stayer.Messages.Count == 1);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Empty(leaver.Messages);

        // The remaining member keeps the stream and is not told it was revoked.
        Assert.Empty(stayer.Of(WireTypes.StreamRevoked));
        Assert.Single(stayer.Session.Streams);

        // A new subscribe by the removed member is denied; the remaining member can still subscribe afresh.
        Assert.Equal(SubscribeStatuses.Denied, (await leaver.SubscribeAsync()).Results.Single().Status);
        Assert.Empty(leaver.Session.Streams);
        Assert.Empty(leaver.Messages);
    }

    private static WireRequestContext Context(FakeConnection connection, GcMemberRemove payload) =>
        new(connection, new Envelope(1, WireTypes.GcMemberRemove, EnvelopeKind.Request, "remove-1", null, null, null, null,
            _codec.EncodePayload(payload)));

    /// <summary>One GC's membership, the log writer, and write access over memory: removing a member updates the fake stream policy.</summary>
    private sealed class FakeMembershipStore(FakeGcLog log, Guid gc, params Guid[] members) : IGcLogWriter, IGcWriteAccess, IGcMembershipSource
    {
        private readonly List<GcMemberRecord> _rows =
            [.. members.Select(m => new GcMemberRecord(gc, m, PrincipalKind.Human, GcMemberRole.Member, 0, null))];

        private long _head = 1;

        public ValueTask<bool> CanWriteAsync(Guid gcId, GcPrincipal writer, CancellationToken ct) =>
            ValueTask.FromResult(_rows.Any(r => r.PrincipalId == writer.Id && r.LeftSeq is null));

        public Task<HashSet<Guid>> LoadActiveMemberIdsAsync(Guid gcId, CancellationToken ct) =>
            Task.FromResult(_rows.Where(r => r.LeftSeq is null).Select(r => r.PrincipalId).ToHashSet());

        public Task<GcMembershipSnapshot?> LoadAsync(Guid gcId, CancellationToken ct) =>
            Task.FromResult<GcMembershipSnapshot?>(
                new GcMembershipSnapshot(new GcRecord(gc, null, GcTypeKeys.General, null), _head, [.. _rows]));

        public Task<AppendResult> AppendAsync(AppendRequest request, CancellationToken ct)
        {
            var change = request.Membership ?? throw new InvalidOperationException("expected a membership change");
            Assert.True(change.Leaves);
            var i = _rows.FindIndex(r => r.PrincipalId == change.PrincipalId);
            _rows[i] = _rows[i] with { LeftSeq = ++_head };
            log.RemoveMember(change.PrincipalId, gc); // the commit: the stream policy now denies them
            return Task.FromResult(new AppendResult(gc, _head, Guid.NewGuid(), false, DateTimeOffset.UnixEpoch));
        }

        public Task<IReadOnlyList<AppendResult>> AppendManyAsync(IReadOnlyList<AppendRequest> requests, CancellationToken ct) =>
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
