using System.Text;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Postgres;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Gc.Write;

namespace Bazaar.Server.Tests.Gc;

/// <summary>
/// Doc 01, "Provenance and trust": "Context builders never deliver quarantined events." A message is quarantined when a
/// <c>quarantine</c> event targets any of its events, or any of its events carries <c>source_trust = 'quarantined'</c>. The original
/// stays in the log and in the viewer reads, for audit; the agent-context reads never return it.
/// </summary>
public sealed class GcQuarantineContextTests(GcDb db) : IClassFixture<GcDb>
{
    private static readonly Guid _author = Guid.CreateVersion7();

    private static MessageBody Body(string text) => new(Encoding.UTF8.GetBytes(text), PlaintextGcBodyCodec.PlaintextKeyId);

    private PgGcStreamSource Source() => new(db.DataSource, new PlaintextGcBodyCodec());

    private static async Task<AppendResult> PostAsync(GcLogWriter writer, Guid gc, string key, string text, SourceTrust trust = SourceTrust.MemberHuman) =>
        await writer.AppendAsync(
            new AppendRequest(gc, GcEventKinds.Message, AuthorKind.Human, _author, trust, key) { Message = Body(text) },
            TestContext.Current.CancellationToken);

    private static Task<AppendResult> QuarantineAsync(GcLogWriter writer, Guid gc, long targetSeq, string key) =>
        writer.AppendAsync(
            new AppendRequest(gc, GcEventKinds.Quarantine, AuthorKind.System, Guid.Empty, SourceTrust.System, key) { TargetSeq = targetSeq },
            TestContext.Current.CancellationToken);

    [Fact]
    public async Task A_message_targeted_by_a_quarantine_event_never_reaches_the_agent_context_reads()
    {
        GcTestSkip.WithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var gc = await db.CreateGcAsync();
        var writer = new GcLogWriter(db.DataSource, new RecordingNotifier());
        var kept1 = await PostAsync(writer, gc, "m1", "kept one");
        var bad = await PostAsync(writer, gc, "m2", "poisoned text");
        var kept2 = await PostAsync(writer, gc, "m3", "kept two");
        await QuarantineAsync(writer, gc, bad.Seq, "q1");
        IGcAgentContextReader context = Source();

        var tail = await context.ReadTailAsync(gc, 10, ct);
        var read = await context.ReadAsync(gc, 0, 0, 0, 10, ct);

        Assert.Equal(["kept one", "kept two"], tail.Select(m => m.Text));
        Assert.Equal(["kept one", "kept two"], read.Select(m => m.Text));
        Assert.DoesNotContain(tail.Concat(read), m => m.Text.Contains("poisoned", StringComparison.Ordinal));
        Assert.NotEqual(0, kept1.Seq + kept2.Seq);
    }

    [Fact]
    public async Task The_original_stays_readable_for_audit_in_the_viewer_reads()
    {
        GcTestSkip.WithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var gc = await db.CreateGcAsync();
        var writer = new GcLogWriter(db.DataSource, new RecordingNotifier());
        var bad = await PostAsync(writer, gc, "m1", "poisoned text");
        await QuarantineAsync(writer, gc, bad.Seq, "q1");

        var viewer = await Source().ReadTailAsync(gc, 10, ct);
        var history = await Source().ReadHistoryAsync(gc, long.MaxValue, 10, ct);

        Assert.Equal("poisoned text", Assert.Single(viewer).Text);
        Assert.Equal("poisoned text", Assert.Single(history.Items).Text);
    }

    [Fact]
    public async Task A_message_written_with_quarantined_trust_never_reaches_the_agent_context_reads()
    {
        GcTestSkip.WithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var gc = await db.CreateGcAsync();
        var writer = new GcLogWriter(db.DataSource, new RecordingNotifier());
        await PostAsync(writer, gc, "m1", "fine");
        await PostAsync(writer, gc, "m2", "flagged at write", SourceTrust.Quarantined);

        var tail = await ((IGcAgentContextReader)Source()).ReadTailAsync(gc, 10, ct);

        Assert.Equal("fine", Assert.Single(tail).Text);
    }

    [Fact]
    public async Task A_quarantined_message_stays_out_after_it_is_edited()
    {
        GcTestSkip.WithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var gc = await db.CreateGcAsync();
        var writer = new GcLogWriter(db.DataSource, new RecordingNotifier());
        var bad = await PostAsync(writer, gc, "m1", "original");
        await QuarantineAsync(writer, gc, bad.Seq, "q1");
        await writer.AppendAsync(
            new AppendRequest(gc, GcEventKinds.MessageEdit, AuthorKind.Human, _author, SourceTrust.MemberHuman, "e1")
            {
                MessageId = bad.MessageId,
                Version = 2,
                Message = Body("edited after quarantine"),
            }, ct);

        var tail = await ((IGcAgentContextReader)Source()).ReadTailAsync(gc, 10, ct);
        var read = await ((IGcAgentContextReader)Source()).ReadAsync(gc, 0, 0, 0, 10, ct);

        Assert.Empty(tail);
        Assert.Empty(read);
    }

    [Fact]
    public async Task The_tail_is_still_full_when_the_newest_messages_are_quarantined()
    {
        GcTestSkip.WithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var gc = await db.CreateGcAsync();
        var writer = new GcLogWriter(db.DataSource, new RecordingNotifier());
        await PostAsync(writer, gc, "m1", "one");
        await PostAsync(writer, gc, "m2", "two");
        var bad = await PostAsync(writer, gc, "m3", "bad");
        await QuarantineAsync(writer, gc, bad.Seq, "q1");

        // A limit of 2 must still return two messages: the predicate sits before the LIMIT.
        var tail = await ((IGcAgentContextReader)Source()).ReadTailAsync(gc, 2, ct);

        Assert.Equal(["one", "two"], tail.Select(m => m.Text));
    }

    [Fact]
    public async Task The_responder_reads_skip_a_quarantined_message()
    {
        GcTestSkip.WithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var gc = await db.CreateGcAsync();
        var writer = new GcLogWriter(db.DataSource, new RecordingNotifier());
        await PostAsync(writer, gc, "m1", "kept");
        var bad = await PostAsync(writer, gc, "m2", "poisoned text");
        await QuarantineAsync(writer, gc, bad.Seq, "q1");
        var store = new Bazaar.Server.Agents.Postgres.PgResponderGcStore(db.DataSource, new PlaintextGcBodyCodec());

        var fresh = await store.ReadNewMessagesAsync(gc, 0, long.MaxValue, 10, ct);
        var history = await store.ReadHistoryAsync(gc, long.MaxValue, 10, ct);

        Assert.Single(fresh);
        Assert.Single(history);
        Assert.DoesNotContain(fresh.Concat(history), m => m.Text.Contains("poisoned", StringComparison.Ordinal));
    }

    [Fact]
    public void Every_agent_context_query_carries_the_quarantine_predicate()
    {
        // Guards the SQL text itself: a refactor that drops the predicate from a context query fails here even without a database.
        foreach (var name in new[] { "_contextReadSql", "_contextTailSql" })
        {
            var sql = (string)typeof(PgGcStreamSource)
                .GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
            Assert.Contains("source_trust = 'quarantined'", sql, StringComparison.Ordinal);
            Assert.Contains("qe.kind = 'quarantine'", sql, StringComparison.Ordinal);
        }
    }
}
