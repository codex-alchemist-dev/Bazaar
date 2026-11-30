using Bazaar.Contracts.Gc;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Server.Gc;
using Bazaar.Server.Gc.Members;
using Bazaar.Server.Gc.Model;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Gc.Wire;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Wire.Connection;
using Bazaar.Server.Wire.Sync;
using Cdax.Settings;

namespace Bazaar.Server.Tests.Gc.Wire;

/// <summary>[PROPOSED] <c>gc.archive</c> and <c>gc.unarchive</c> over in-memory fakes (no Postgres, no Docker).</summary>
public sealed class GcArchiveHandlerTests
{
    private static readonly JsonWireCodec _codec = new();
    private static readonly Guid _gc = Guid.Parse("00000000-0000-7000-8000-0000000000a1");
    private static readonly Guid _owner = Guid.Parse("00000000-0000-7000-8000-0000000000a2");
    private static readonly Guid _member = Guid.Parse("00000000-0000-7000-8000-0000000000a3");
    private static readonly Guid _observer = Guid.Parse("00000000-0000-7000-8000-0000000000a4");
    private static readonly Guid _stranger = Guid.Parse("00000000-0000-7000-8000-0000000000a5");
    private static readonly Guid _creator = Guid.Parse("00000000-0000-7000-8000-0000000000a6");

    private readonly FakeGc _gcState = new();

    private static WireRequestContext Context(Guid who, string kind, string type, object payload, string id = "req-1") =>
        new(new FakeConnection(new PrincipalRef(who, kind)),
            new Envelope(1, type, EnvelopeKind.Request, id, null, null, null, null,
                payload switch
                {
                    GcArchive a => _codec.EncodePayload(a),
                    GcUnarchive u => _codec.EncodePayload(u),
                    _ => throw new ArgumentOutOfRangeException(nameof(payload)),
                }));

    private ValueTask<WireReply> ArchiveAsync(Guid who, string kind, string id = "req-1") =>
        new GcArchiveHandler(_gcState, _gcState, _gcState).HandleAsync(
            Context(who, kind, WireTypes.GcArchive, new GcArchive(_gc), id), CancellationToken.None);

    private ValueTask<WireReply> UnarchiveAsync(Guid who, string kind, ISettingStore? settings, string id = "req-2") =>
        new GcUnarchiveHandler(_gcState, _gcState, _gcState, settings).HandleAsync(
            Context(who, kind, WireTypes.GcUnarchive, new GcUnarchive(_gc), id), CancellationToken.None);

    [Fact]
    public async Task The_owner_archives_with_one_system_event_that_carries_the_archive_change()
    {
        var reply = await ArchiveAsync(_owner, "owner");

        Assert.True(reply.IsOk);
        var append = Assert.Single(_gcState.Appended);
        Assert.Equal((GcEventKinds.System, GcArchiveChange.Archive, _owner, "req-1", 5L), (append.Kind, append.Archive, append.AuthorId, append.ClientMsgId, append.ExpectedHeadSeq));
        Assert.Contains("\"archived\"", append.PayloadJson);
        Assert.NotNull(_gcState.ArchivedAt);
        Assert.Equal(6, _codec.DecodePayload<GcArchiveResult>(new Envelope(1, "r", EnvelopeKind.Response, null, null, null, null, null, reply.Payload)).N);
    }

    [Theory]
    [InlineData("a3", "human")]
    [InlineData("a4", "human")]
    public async Task A_plain_member_or_observer_may_not_archive(string who, string kind)
    {
        var id = Guid.Parse($"00000000-0000-7000-8000-0000000000{who}");

        var reply = await ArchiveAsync(id, kind);

        Assert.False(reply.IsOk);
        Assert.Equal(WireErrorCodes.BadRequest, reply.Error!.Code);
        Assert.Empty(_gcState.Appended);
    }

    [Fact]
    public async Task The_gc_creator_may_archive_and_the_change_is_atomic_with_the_event()
    {
        var reply = await ArchiveAsync(_creator, "human");

        Assert.True(reply.IsOk);
        var append = Assert.Single(_gcState.Appended);
        Assert.Equal((GcEventKinds.System, GcArchiveChange.Archive, _creator), (append.Kind, append.Archive, append.AuthorId));
        Assert.NotNull(_gcState.ArchivedAt);
    }

    [Fact]
    public async Task The_creator_gets_no_extra_right_to_unarchive_under_the_owner_policy()
    {
        _gcState.ArchivedAt = DateTimeOffset.UnixEpoch;

        var reply = await new GcUnarchiveHandler(_gcState, _gcState, _gcState).HandleAsync(
            Context(_creator, "human", WireTypes.GcUnarchive, new GcUnarchive(_gc)), CancellationToken.None);

        Assert.False(reply.IsOk);
        Assert.Empty(_gcState.Appended);
    }

    [Fact]
    public async Task A_stranger_gets_not_found_and_nothing_is_written()
    {
        var reply = await ArchiveAsync(_stranger, "human");

        Assert.Equal(WireErrorCodes.NotFound, reply.Error!.Code);
        Assert.Empty(_gcState.Appended);
    }

    [Fact]
    public async Task A_request_without_an_id_is_refused()
    {
        var reply = await new GcArchiveHandler(_gcState, _gcState, _gcState).HandleAsync(
            Context(_owner, "owner", WireTypes.GcArchive, new GcArchive(_gc), id: ""), CancellationToken.None);

        Assert.Equal(WireErrorCodes.BadRequest, reply.Error!.Code);
    }

    [Fact]
    public async Task Archiving_an_archived_gc_is_refused_and_unarchiving_a_live_one_too()
    {
        _gcState.ArchivedAt = DateTimeOffset.UnixEpoch;
        Assert.False((await ArchiveAsync(_owner, "owner")).IsOk);

        _gcState.ArchivedAt = null;
        Assert.False((await UnarchiveAsync(_owner, "owner", null)).IsOk);
        Assert.Empty(_gcState.Appended);
    }

    [Fact]
    public async Task The_owner_unarchives_whatever_the_policy()
    {
        _gcState.ArchivedAt = DateTimeOffset.UnixEpoch;

        var reply = await UnarchiveAsync(_owner, "owner", new PolicyStore(GcUnarchivePolicy.Owner));

        Assert.True(reply.IsOk);
        var append = Assert.Single(_gcState.Appended);
        Assert.Equal(GcArchiveChange.Unarchive, append.Archive);
        Assert.Null(_gcState.ArchivedAt);
    }

    [Fact]
    public async Task A_member_unarchives_only_under_the_any_member_policy()
    {
        _gcState.ArchivedAt = DateTimeOffset.UnixEpoch;

        Assert.False((await UnarchiveAsync(_member, "human", new PolicyStore(GcUnarchivePolicy.Owner))).IsOk);
        Assert.Empty(_gcState.Appended);

        Assert.True((await UnarchiveAsync(_member, "human", new PolicyStore(GcUnarchivePolicy.AnyMember))).IsOk);
        Assert.Null(_gcState.ArchivedAt);
    }

    [Fact]
    public async Task An_observer_cannot_unarchive_even_under_the_any_member_policy()
    {
        _gcState.ArchivedAt = DateTimeOffset.UnixEpoch;

        var reply = await UnarchiveAsync(_observer, "human", new PolicyStore(GcUnarchivePolicy.AnyMember));

        Assert.False(reply.IsOk);
        Assert.NotNull(_gcState.ArchivedAt);
    }

    [Fact]
    public async Task A_settings_store_that_is_missing_or_down_leaves_unarchive_owner_only()
    {
        _gcState.ArchivedAt = DateTimeOffset.UnixEpoch;

        Assert.False((await UnarchiveAsync(_member, "human", null)).IsOk);
        Assert.False((await UnarchiveAsync(_member, "human", new PolicyStore(GcUnarchivePolicy.AnyMember, fail: true))).IsOk);
        Assert.Empty(_gcState.Appended);

        Assert.True((await UnarchiveAsync(_owner, "owner", new PolicyStore(GcUnarchivePolicy.AnyMember, fail: true))).IsOk);
    }

    [Fact]
    public async Task A_head_that_moves_under_the_plan_is_planned_again()
    {
        _gcState.StaleOnce = true;

        var reply = await ArchiveAsync(_owner, "owner");

        Assert.True(reply.IsOk);
        Assert.Equal(2, _gcState.Attempts);
    }

    private sealed class PolicyStore(GcUnarchivePolicy policy, bool fail = false) : ISettingStore
    {
        public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default)
        {
            if (fail)
                throw new InvalidOperationException("down");
            object value = key.Name == GcSettings.UnarchivePolicyKey.Name ? policy : key.Default!;
            return Task.FromResult((T)value);
        }

        public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SettingWriteResult> SetJsonAsync(string key, System.Text.Json.JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    /// <summary>One GC as a log writer, read access and membership source, so what a handler appends is what the next plan reads.</summary>
    private sealed class FakeGc : IGcLogWriter, IGcReadAccess, IGcMembershipSource
    {
        private long _head = 5;

        public DateTimeOffset? ArchivedAt { get; set; }

        public bool StaleOnce { get; set; }

        public int Attempts { get; private set; }

        public List<AppendRequest> Appended { get; } = [];

        public ValueTask<GcReadGrant> GetGrantAsync(Guid gcId, GcPrincipal viewer, CancellationToken ct) =>
            ValueTask.FromResult(viewer.Kind == PrincipalKind.Owner || viewer.Id == _member || viewer.Id == _observer || viewer.Id == _creator
                ? GcReadGrant.Full
                : GcReadGrant.Denied);

        public Task<GcMembershipSnapshot?> LoadAsync(Guid gcId, CancellationToken ct) =>
            Task.FromResult<GcMembershipSnapshot?>(new GcMembershipSnapshot(
                new GcRecord(_gc, null, GcTypeKeys.General, ArchivedAt, _creator),
                _head,
                [
                    new GcMemberRecord(_gc, _member, PrincipalKind.Human, GcMemberRole.Member, 1, null),
                    new GcMemberRecord(_gc, _observer, PrincipalKind.Human, GcMemberRole.Observer, 1, null),
                ]));

        public Task<AppendResult> AppendAsync(AppendRequest request, CancellationToken ct)
        {
            Attempts++;
            if (StaleOnce)
            {
                StaleOnce = false;
                _head++;
                throw new GcStaleHeadException(request.GcId, request.ExpectedHeadSeq!.Value, _head);
            }

            Appended.Add(request);
            ArchivedAt = request.Archive == GcArchiveChange.Archive ? DateTimeOffset.UnixEpoch : null;
            return Task.FromResult(new AppendResult(request.GcId, ++_head, Guid.NewGuid(), false, DateTimeOffset.UnixEpoch));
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
