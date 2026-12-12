using Bazaar.Contracts.Gc;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Server.Gc.Members;
using Bazaar.Server.Gc.Model;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Gc.Wire;
using Bazaar.Server.Wire.Connection;
using Bazaar.Server.Wire.Sync;

namespace Bazaar.Server.Tests.Gc.Wire;

/// <summary>The <c>gc.members</c> handler (wire 1.5, doc 02 "GC members") over fakes, no database.</summary>
public sealed class GcMembersHandlerTests
{
    private static readonly JsonWireCodec _codec = new();
    private static readonly Guid _gc = Guid.CreateVersion7();
    private static readonly Guid _me = Guid.CreateVersion7();
    private static readonly Guid _claude = Guid.CreateVersion7();
    private static readonly Guid _gone = Guid.CreateVersion7();

    private static GcMemberRecord Member(Guid id, PrincipalKind kind, GcMemberRole role = GcMemberRole.Member, long? left = null) =>
        new(_gc, id, kind, role, 1, left);

    private static async Task<WireReply> AskAsync(GcReadGrant grant, GcMembershipSnapshot? snapshot, IGcAuthorBadgeSource? badges)
    {
        var handler = new GcMembersHandler(new Snapshot(snapshot), new Grant(grant), badges);
        var context = new WireRequestContext(new Connection(new PrincipalRef(_me, "human")),
            new Envelope(1, WireTypes.GcMembers, EnvelopeKind.Request, "r1", null, null, null, null, _codec.EncodePayload(new GcMembersRequest(_gc))));
        return await handler.HandleAsync(context, TestContext.Current.CancellationToken);
    }

    private static GcMembersReply Decode(WireReply reply)
    {
        Assert.True(reply.IsOk, reply.Error?.Code);
        return _codec.DecodePayload<GcMembersReply>(new Envelope(1, "r", EnvelopeKind.Response, null, null, null, null, null, reply.Payload));
    }

    private static GcMembershipSnapshot Roster(params GcMemberRecord[] members) =>
        new(new GcRecord(_gc, null, "general", null, null), 5, members);

    [Fact]
    public async Task Members_are_ordered_by_name_with_unnamed_ones_first()
    {
        var unnamed = Guid.CreateVersion7();
        var reply = Decode(await AskAsync(GcReadGrant.Full,
            Roster(Member(_me, PrincipalKind.Human), Member(_claude, PrincipalKind.Agent), Member(unnamed, PrincipalKind.Human)),
            new Names(new() { [_me] = "Dom", [_claude] = "Claude" })));

        Assert.Equal([null, "Claude", "Dom"], reply.Items.Select(i => i.Name));
    }

    [Fact]
    public async Task Members_who_left_are_not_listed()
    {
        var reply = Decode(await AskAsync(GcReadGrant.Full,
            Roster(Member(_me, PrincipalKind.Human), Member(_gone, PrincipalKind.Agent, left: 3)), new Names(new() { [_me] = "Dom" })));

        Assert.Equal([_me], reply.Items.Select(i => i.PrincipalId));
    }

    [Fact]
    public async Task Names_kinds_and_roles_come_through()
    {
        var observer = Guid.CreateVersion7();
        var reply = Decode(await AskAsync(GcReadGrant.Full,
            Roster(Member(_claude, PrincipalKind.Agent), Member(observer, PrincipalKind.Human, GcMemberRole.Observer)),
            new Names(new() { [_claude] = "Claude" })));

        var agent = reply.Items.Single(i => i.PrincipalId == _claude);
        Assert.Equal(("Claude", "agent", "member"), (agent.Name, agent.Kind, agent.Role));
        var human = reply.Items.Single(i => i.PrincipalId == observer);
        Assert.Equal((null, "human", "observer"), (human.Name, human.Kind, human.Role));
    }

    [Fact]
    public async Task Without_a_badge_source_every_name_is_null_but_the_members_still_answer()
    {
        var reply = Decode(await AskAsync(GcReadGrant.Full, Roster(Member(_claude, PrincipalKind.Agent)), null));

        Assert.Equal(_claude, Assert.Single(reply.Items).PrincipalId);
        Assert.Null(reply.Items[0].Name);
    }

    [Fact]
    public async Task A_caller_without_full_read_access_gets_not_found_like_a_missing_gc()
    {
        foreach (var grant in new[] { GcReadGrant.Denied, GcReadGrant.Through(4), GcReadGrant.From(2) })
        {
            var reply = await AskAsync(grant, Roster(Member(_me, PrincipalKind.Human)), null);
            Assert.False(reply.IsOk);
            Assert.Equal(WireErrorCodes.NotFound, reply.Error!.Code);
        }

        var missing = await AskAsync(GcReadGrant.Full, null, null);
        Assert.Equal(WireErrorCodes.NotFound, missing.Error!.Code);
    }

    private sealed class Snapshot(GcMembershipSnapshot? snapshot) : IGcMembershipSource
    {
        public Task<GcMembershipSnapshot?> LoadAsync(Guid gcId, CancellationToken ct) => Task.FromResult(snapshot);
    }

    private sealed class Grant(GcReadGrant grant) : IGcReadAccess
    {
        public ValueTask<GcReadGrant> GetGrantAsync(Guid gcId, GcPrincipal viewer, CancellationToken ct) => ValueTask.FromResult(grant);
    }

    private sealed class Names(Dictionary<Guid, string> names) : IGcAuthorBadgeSource
    {
        public ValueTask<IReadOnlyDictionary<Guid, GcAuthorBadge>> GetBadgesAsync(IReadOnlyCollection<GcBadgeAuthor> authors, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyDictionary<Guid, GcAuthorBadge>>(
                authors.Where(a => names.ContainsKey(a.AuthorId)).ToDictionary(a => a.AuthorId, a => new GcAuthorBadge(a.Kind, null, names[a.AuthorId])));
    }

    private sealed class Connection(PrincipalRef principal) : IWireConnection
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
