using System.Data.Common;
using Bazaar.Contracts.Gc;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Server.Gc;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Mentions;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Gc.Refs;
using Bazaar.Server.Gc.Wire;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Settings;
using Bazaar.Server.Tests.Settings;
using Bazaar.Server.Wire.Connection;
using Bazaar.Server.Wire.Sync;
using Cdax.Core;
using Cdax.Settings;

namespace Bazaar.Server.Tests.Gc.Wire;

/// <summary>gc.send attachments (wire 1.6, doc 01 "References in one transaction"), over in-memory fakes (no Postgres).</summary>
public sealed class GcSendRefsTests
{
    private static readonly JsonWireCodec _codec = new();
    private static readonly Guid _gc = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid _author = Guid.Parse("00000000-0000-0000-0000-0000000000b1");
    private static readonly Guid _bob = Guid.Parse("00000000-0000-0000-0000-0000000000b2");
    private const string _hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public async Task Refs_reach_the_append_with_resolver_snapshots_and_empty_objects_for_the_rest()
    {
        var h = new Harness(new FixedResolver("task", id => $$"""{"title":"{{id}}","state":"ready"}"""), new FixedResolver("blob", _ => """{"mediaType":"image/png","size":3}"""));
        var reply = await h.SendAsync([
            new WirePostRef("task", "t1"), new WirePostRef("blob", _hash, "text/evil"),
            new WirePostRef("pr", "https://example.test/pr/1"), new WirePostRef("vault_doc", "docs/a.md")]);

        Assert.True(reply.IsOk);
        var refs = h.Writer.Last!.Refs;
        Assert.Equal(["task", "blob", "pr", "vault_doc"], refs.Select(r => r.Kind));
        Assert.Equal("""{"title":"t1","state":"ready"}""", refs[0].SnapshotJson);
        Assert.Equal("""{"mediaType":"image/png","size":3}""", refs[1].SnapshotJson);
        Assert.Equal("{}", refs[2].SnapshotJson);
        Assert.Equal("{}", refs[3].SnapshotJson);
        Assert.Equal("text/evil", h.Resolved.Single(r => r.Kind == "blob").Hint);
    }

    [Fact]
    public async Task A_send_without_refs_is_unchanged()
    {
        var h = new Harness();
        Assert.True((await h.SendAsync(null)).IsOk);
        Assert.Empty(h.Writer.Last!.Refs);
    }

    [Theory]
    [InlineData("nope", "1")]
    [InlineData("gc", "")]
    [InlineData("pr", "http://example.test/pr/1")]
    [InlineData("pr", "not a url")]
    [InlineData("blob", _hash)]
    public async Task A_bad_ref_is_refused_and_nothing_is_written(string kind, string id)
    {
        var h = new Harness();
        var reply = await h.SendAsync([new WirePostRef(kind, id)]);

        Assert.False(reply.IsOk);
        Assert.Null(h.Writer.Last);
    }

    [Fact]
    public async Task A_too_long_id_a_duplicate_and_a_null_resolver_answer_are_refused()
    {
        var h = new Harness(new FixedResolver("task", _ => null));
        Assert.False((await h.SendAsync([new WirePostRef("gc", new string('x', 301))], "r1")).IsOk);
        Assert.False((await h.SendAsync([new WirePostRef("gc", "g"), new WirePostRef("gc", "g")], "r2")).IsOk);
        Assert.False((await h.SendAsync([new WirePostRef("task", "missing")], "r3")).IsOk);
        Assert.Null(h.Writer.Last);
    }

    [Fact]
    public async Task The_count_cap_is_20_and_the_setting_can_only_tighten_it()
    {
        var twentyOne = Enumerable.Range(0, 21).Select(i => new WirePostRef("gc", "g" + i)).ToList();
        var h = new Harness();
        Assert.True((await h.SendAsync(twentyOne.Take(20).ToList(), "r1")).IsOk);
        Assert.False((await h.SendAsync(twentyOne, "r2")).IsOk);

        var store = new InMemorySettingStore(BuiltInSettingRegistries.WithContributions([new GcSettingContribution()]), new InMemorySettingAuditSink());
        var actor = new SettingActor(Principal.User("test"), SettingRole.Operator);
        Assert.Equal(SettingWriteOutcome.Rejected, (await store.SetAsync(GcSettings.RefsMaxPerMessageKey, 21, actor, cancellationToken: TestContext.Current.CancellationToken)).Outcome);
        Assert.Equal(SettingWriteOutcome.Accepted, (await store.SetAsync(GcSettings.RefsMaxPerMessageKey, 2, actor, cancellationToken: TestContext.Current.CancellationToken)).Outcome);
        var tight = new Harness(settings: store);
        Assert.True((await tight.SendAsync(twentyOne.Take(2).ToList(), "r3")).IsOk);
        Assert.False((await tight.SendAsync(twentyOne.Take(3).ToList(), "r4")).IsOk);
    }

    [Fact]
    public async Task The_first_resolver_registered_for_a_kind_wins()
    {
        var h = new Harness(new FixedResolver("task", _ => """{"who":"first"}"""), new FixedResolver("task", _ => """{"who":"second"}"""));
        Assert.True((await h.SendAsync([new WirePostRef("task", "t")])).IsOk);
        Assert.Equal("""{"who":"first"}""", h.Writer.Last!.Refs.Single().SnapshotJson);
    }

    private sealed class FixedResolver(string kind, Func<string, string?> answer) : IEntryRefSnapshotResolver
    {
        public string Kind => kind;

        public ValueTask<string?> ResolveAsync(string id, Guid posterId, string? mediaTypeHint, CancellationToken ct) => ValueTask.FromResult(answer(id));
    }

    private sealed class Harness(params IEntryRefSnapshotResolver[] resolvers)
    {
        private readonly Cdax.Settings.ISettingStore? _settings;

        public Harness(InMemorySettingStore settings) : this() => _settings = settings;

        public FakeWriter Writer { get; } = new();

        public List<(string Kind, string? Hint)> Resolved { get; } = [];

        public async Task<WireReply> SendAsync(IReadOnlyList<WirePostRef>? refs, string requestId = "req-1")
        {
            var handler = new GcSendHandler(Writer, new PlaintextGcBodyCodec(), new FakeAccess(), new FakeInbox(), _settings, resolvers: resolvers.Select(r => (IEntryRefSnapshotResolver)new Recording(r, Resolved)).ToList());
            var connection = new FakeConnection(new PrincipalRef(_author, "human"));
            var context = new WireRequestContext(connection, new Envelope(1, WireTypes.GcSend, EnvelopeKind.Request, requestId, null, null, null, null,
                _codec.EncodePayload(new GcSend(_gc, "hi", null, null, null, refs))));
            return await handler.HandleAsync(context, TestContext.Current.CancellationToken);
        }
    }

    private sealed class Recording(IEntryRefSnapshotResolver inner, List<(string Kind, string? Hint)> log) : IEntryRefSnapshotResolver
    {
        public string Kind => inner.Kind;

        public ValueTask<string?> ResolveAsync(string id, Guid posterId, string? mediaTypeHint, CancellationToken ct)
        {
            log.Add((inner.Kind, mediaTypeHint));
            return inner.ResolveAsync(id, posterId, mediaTypeHint, ct);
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
