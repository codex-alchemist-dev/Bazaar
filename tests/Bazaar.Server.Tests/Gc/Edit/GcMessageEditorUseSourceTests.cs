using System.Text;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Edit;
using Bazaar.Server.Gc.Model;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Settings;
using Bazaar.Server.Tests.Settings;
using Cdax.Core;
using Cdax.Settings;

namespace Bazaar.Server.Tests.Gc.Edit;

/// <summary>The edit path asks the registered use sources, and writes the "source edited after use" note when one says yes (doc 01, Edits).</summary>
public class GcMessageEditorUseSourceTests
{
    private static readonly Guid _gc = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid _message = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid _author = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static async Task<GcMessageEditPlanResult> PlanAsync(params IGcMessageUseSource[] sources)
    {
        var editor = new GcMessageEditor(
            writer: null!,
            new PlaintextGcBodyCodec(),
            new FixedSource(),
            new InMemorySettingStore(BuiltInSettingRegistries.WithContributions([new GcSettingContribution()]), new InMemorySettingAuditSink()),
            useSources: sources);
        return await editor.PlanAsync([new GcMessageEdit(_gc, _message, _author, Bazaar.Contracts.Gc.PrincipalKind.Human, "new text", "req-1")], CancellationToken.None);
    }

    [Fact]
    public async Task No_use_source_means_no_note()
    {
        var planned = Assert.IsType<GcMessageEditPlanned>(await PlanAsync());

        Assert.Single(planned.Rows);
    }

    [Fact]
    public async Task A_source_that_says_the_message_was_acted_on_adds_the_note_in_the_same_batch()
    {
        var source = new Source(true);

        var planned = Assert.IsType<GcMessageEditPlanned>(await PlanAsync(new Source(false), source));

        Assert.Equal(2, planned.Rows.Count);
        var note = planned.Rows[1];
        Assert.Equal(GcEventKinds.System, note.Kind);
        Assert.Equal(7, note.TargetSeq);
        Assert.Contains("source edited after use", note.PayloadJson);
        Assert.Equal(5, source.FirstSeqSeen);
    }

    [Fact]
    public async Task A_failing_source_never_blocks_the_edit()
    {
        var planned = Assert.IsType<GcMessageEditPlanned>(await PlanAsync(new ThrowingSource()));

        Assert.Single(planned.Rows);
    }

    [Fact]
    public async Task The_message_cap_is_the_setting_and_it_can_only_be_tightened()
    {
        var store = new InMemorySettingStore(BuiltInSettingRegistries.WithContributions([new GcSettingContribution()]), new InMemorySettingAuditSink());
        Assert.Equal(32768, await GcSettings.MessageMaxBytesAsync(store, CancellationToken.None));
        Assert.Equal(32768, await GcSettings.MessageMaxBytesAsync(null, CancellationToken.None));
        var loosen = await store.SetAsync(GcSettings.MessageMaxBytesKey, 40000, new SettingActor(Principal.User("test"), SettingRole.Operator), cancellationToken: CancellationToken.None);
        Assert.Equal(SettingWriteOutcome.Rejected, loosen.Outcome);

        var editor = new GcMessageEditor(null!, new PlaintextGcBodyCodec(), new FixedSource(), TightStore(10));
        var refused = Assert.IsType<GcMessageEditPlanRefused>(
            await editor.PlanAsync([new GcMessageEdit(_gc, _message, _author, Bazaar.Contracts.Gc.PrincipalKind.Human, "this text is longer than ten bytes", "req-2")], CancellationToken.None));
        Assert.IsType<GcMessageEditRefused>(refused.Outcome);
    }

    private static InMemorySettingStore TightStore(int bytes)
    {
        var store = new InMemorySettingStore(BuiltInSettingRegistries.WithContributions([new GcSettingContribution()]), new InMemorySettingAuditSink());
        var written = store.SetAsync(GcSettings.MessageMaxBytesKey, bytes, new SettingActor(Principal.User("test"), SettingRole.Operator)).GetAwaiter().GetResult();
        Assert.True(written.Outcome == SettingWriteOutcome.Accepted, written.Reason);
        return store;
    }

    private sealed class Source(bool actedOn) : IGcMessageUseSource
    {
        public long FirstSeqSeen { get; private set; }

        public Task<bool> WasActedOnAsync(Guid gcId, Guid messageId, long firstSeq, CancellationToken ct)
        {
            FirstSeqSeen = firstSeq;
            return Task.FromResult(actedOn);
        }
    }

    private sealed class ThrowingSource : IGcMessageUseSource
    {
        public Task<bool> WasActedOnAsync(Guid gcId, Guid messageId, long firstSeq, CancellationToken ct) => throw new InvalidOperationException("down");
    }

    private sealed class FixedSource : IGcEditSource
    {
        public Task<GcEditSnapshot?> LoadAsync(Guid gcId, Guid messageId, CancellationToken ct) =>
            Task.FromResult<GcEditSnapshot?>(new GcEditSnapshot(
                new GcRecord(gcId, null, "general", null),
                _author,
                DateTimeOffset.UnixEpoch,
                Version: 1,
                VersionSeq: 7,
                Encoding.UTF8.GetBytes("old text"),
                PlaintextGcBodyCodec.PlaintextKeyId,
                ReadOnlyMemory<byte>.Empty,
                FirstSeq: 5));

        public Task<(long Seq, int Version)?> FindPriorEditAsync(Guid gcId, Guid messageId, Guid editorId, string clientMsgId, CancellationToken ct) =>
            Task.FromResult<(long Seq, int Version)?>(null);
    }

    [Fact]
    public async Task Two_edits_planned_against_the_same_version_do_not_surface_a_raw_failure()
    {
        // Both edits plan version 2. The writer refuses the second one on the message-version key; the editor must answer with a refusal.
        var editor = new GcMessageEditor(
            new ConflictingWriter(),
            new PlaintextGcBodyCodec(),
            new FixedSource(),
            new InMemorySettingStore(BuiltInSettingRegistries.WithContributions([new GcSettingContribution()]), new InMemorySettingAuditSink()));

        var outcome = await editor.EditAsync(new GcMessageEdit(_gc, _message, _author, Bazaar.Contracts.Gc.PrincipalKind.Human, "new text", "req-3"), CancellationToken.None);

        var refused = Assert.IsType<GcMessageEditRefused>(outcome);
        Assert.Contains("edited at the same time", refused.Reason);
    }

    private sealed class ConflictingWriter : IGcLogWriter
    {
        public Task<IReadOnlyList<AppendResult>> AppendManyAsync(IReadOnlyList<AppendRequest> requests, CancellationToken ct) =>
            throw new GcMessageVersionConflictException(_gc, _message);

        public Task<AppendResult> AppendAsync(AppendRequest request, CancellationToken ct) => throw new NotSupportedException();
    }
}
