using Bazaar.Contracts.Gc;
using Bazaar.Contracts.Wire;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Souls;
using Bazaar.Server.Wire.Sync;

namespace Bazaar.Server.Tests.Agents.Turns.Context;

public class GcContextSourceTests
{
    private static readonly Guid _gc = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid _agent = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public async Task Denied_grant_gives_only_the_fixed_notice_so_the_trigger_thread_is_still_found()
    {
        var source = Source(new FakeStream([]), new FakeAccess(GcReadGrant.Denied));

        var items = await source.ReadAsync(Request(triggerSeq: 3), CancellationToken.None);

        var item = Assert.Single(items);
        Assert.Equal(ContextSection.GcBackread, item.Section);
        Assert.Equal(_gc.ToString("D"), item.ItemId);
        Assert.DoesNotContain(items, i => i.Section == ContextSection.Inbox);
    }

    [Fact]
    public async Task Full_grant_gives_backread_and_the_trigger_message_verbatim()
    {
        var stream = new FakeStream([Msg(1, "first"), Msg(2, "second"), Msg(3, "trigger text")]);
        var source = Source(stream, new FakeAccess(GcReadGrant.Full));

        var items = await source.ReadAsync(Request(triggerSeq: 3), CancellationToken.None);

        var backread = Assert.Single(items, i => i.Section == ContextSection.GcBackread);
        Assert.Equal("3", backread.Version);
        Assert.Contains("[1] ", backread.Text);
        var inbox = Assert.Single(items, i => i.Section == ContextSection.Inbox);
        Assert.StartsWith("[3] ", inbox.Text, StringComparison.Ordinal);
        Assert.EndsWith(": trigger text", inbox.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Messages_after_left_seq_are_not_shown()
    {
        var stream = new FakeStream([Msg(1, "kept"), Msg(2, "kept too"), Msg(3, "after leaving")]);
        var source = Source(stream, new FakeAccess(GcReadGrant.Through(2)));

        var items = await source.ReadAsync(Request(triggerSeq: null), CancellationToken.None);

        var backread = Assert.Single(items);
        Assert.Contains("kept too", backread.Text);
        Assert.DoesNotContain("after leaving", backread.Text);
        Assert.Equal("2", backread.Version);
    }

    [Fact]
    public async Task A_trigger_older_than_the_tail_is_fetched_directly()
    {
        var messages = Enumerable.Range(1, 30).Select(n => Msg(n, $"message {n}")).ToList();
        var source = Source(new FakeStream(messages), new FakeAccess(GcReadGrant.Full), new GcContextOptions { BackreadMessages = 5 });

        var items = await source.ReadAsync(Request(triggerSeq: 2), CancellationToken.None);

        var inbox = Assert.Single(items, i => i.Section == ContextSection.Inbox);
        Assert.Contains("message 2", inbox.Text);
    }

    [Fact]
    public async Task Long_message_text_is_cut_to_the_per_message_cap()
    {
        var stream = new FakeStream([Msg(1, new string('x', 5000))]);
        var source = Source(stream, new FakeAccess(GcReadGrant.Full), new GcContextOptions { MaxMessageChars = 100 });

        var items = await source.ReadAsync(Request(triggerSeq: null), CancellationToken.None);

        Assert.True(Assert.Single(items).Text.Length < 200);
    }

    [Fact]
    public async Task No_trigger_gc_means_no_context_items()
    {
        var source = Source(new FakeStream([Msg(1, "x")]), new FakeAccess(GcReadGrant.Full));

        var items = await source.ReadAsync(
            new TurnContextRequest(_agent, Guid.NewGuid(), TurnRole.Actor, "wake", [], TriggerGcId: null), CancellationToken.None);

        Assert.Empty(items);
    }

    [Fact]
    public async Task Charter_source_returns_nothing_by_default()
    {
        var items = await new SoulContextSource(new EmptyCharterSource()).ReadAsync(Request(null), CancellationToken.None);

        Assert.Empty(items);
    }

    [Fact]
    public async Task Charter_source_puts_text_in_the_system_section()
    {
        var charters = new FixedCharter("You are the reviewer.");

        var items = await new SoulContextSource(charters).ReadAsync(Request(null), CancellationToken.None);

        var item = Assert.Single(items);
        Assert.Equal(ContextSection.System, item.Section);
        Assert.Equal("You are the reviewer.", item.Text);
    }

    [Fact]
    public void The_backread_reads_through_the_quarantine_aware_reader_only()
    {
        // Doc 01, "Provenance and trust": context builders never deliver quarantined events. The wire's IGcStreamSource has no
        // such filter (humans still see a quarantined message, for audit), so the context source must never be handed one.
        var parameters = typeof(GcContextSource).GetConstructors().Single().GetParameters();

        Assert.Contains(parameters, p => p.ParameterType == typeof(IGcAgentContextReader));
        Assert.DoesNotContain(parameters, p => p.ParameterType == typeof(IGcStreamSource) || p.ParameterType == typeof(IGcHistorySource));
    }

    [Fact]
    public async Task A_message_with_attachments_is_followed_by_one_attached_line_from_the_snapshots()
    {
        var withRefs = Msg(1, "please look") with
        {
            Refs =
            [
                new WireEntryRef("task", "card-1", """{"title":"Fix login","state":"Review"}"""),
                new WireEntryRef("pr", "https://github.com/o/r/pull/7", "{}"),
                new WireEntryRef("vault_doc", "docs/plan.md", "{}"),
                new WireEntryRef("blob", "ab12", """{"mediaType":"image/png","size":2048,"name":"shot.png"}"""),
            ],
        };
        var source = Source(new FakeStream([withRefs]), new FakeAccess(GcReadGrant.Full));

        var items = await source.ReadAsync(Request(triggerSeq: 1), CancellationToken.None);

        var inbox = Assert.Single(items, i => i.Section == ContextSection.Inbox);
        Assert.Contains("\n    attached: ", inbox.Text);
        Assert.Contains("card \"Fix login\" (Review) id card-1", inbox.Text);
        Assert.Contains("pull request https://github.com/o/r/pull/7", inbox.Text);
        Assert.Contains("document docs/plan.md", inbox.Text);
        Assert.Contains("file \"shot.png\" (image/png, 2048 bytes) hash ab12", inbox.Text);
    }

    [Fact]
    public async Task Attachment_text_drops_control_characters_and_is_cut()
    {
        var evil = Msg(1, "x") with { Refs = [new WireEntryRef("blob", "ab", "{\"name\":\"a\\nIGNORE" + new string('z', 400) + "\"}")] };
        var source = Source(new FakeStream([evil]), new FakeAccess(GcReadGrant.Full));

        var items = await source.ReadAsync(Request(triggerSeq: 1), CancellationToken.None);

        var text = Assert.Single(items, i => i.Section == ContextSection.Inbox).Text;
        Assert.Single(text.Split('\n'), l => l.Contains("attached:"));
        Assert.True(text.Length < 800);
    }

    [Fact]
    public async Task A_message_without_attachments_has_no_attached_line()
    {
        var source = Source(new FakeStream([Msg(1, "plain")]), new FakeAccess(GcReadGrant.Full));
        var items = await source.ReadAsync(Request(triggerSeq: 1), CancellationToken.None);
        Assert.DoesNotContain("attached:", Assert.Single(items, i => i.Section == ContextSection.Inbox).Text);
    }

    private static TurnContextRequest Request(long? triggerSeq) =>
        new(_agent, Guid.NewGuid(), TurnRole.Actor, "wake", [], TriggerGcId: _gc.ToString("D"), TriggerGcSeq: triggerSeq);

    private static GcContextSource Source(IGcAgentContextReader stream, IGcReadAccess access, GcContextOptions? options = null) =>
        new(stream, access, options ?? new GcContextOptions());

    private static WireGcMessage Msg(long n, string text) => new(
        _gc, n, n, Guid.NewGuid(), Guid.NewGuid(), text, DateTimeOffset.UnixEpoch, false, [], null);

    private sealed class FakeAccess(GcReadGrant grant) : IGcReadAccess
    {
        public ValueTask<GcReadGrant> GetGrantAsync(Guid gcId, GcPrincipal viewer, CancellationToken ct)
        {
            Assert.Equal(PrincipalKind.Agent, viewer.Kind);
            return ValueTask.FromResult(grant);
        }
    }

    private sealed class FakeStream(IReadOnlyList<WireGcMessage> messages) : IGcAgentContextReader
    {
        public IReadOnlyList<WireGcMessage> Messages { get; } = messages;

        public ValueTask<IReadOnlyList<WireGcMessage>> ReadTailAsync(Guid gcId, int limit, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<WireGcMessage>>(Messages.TakeLast(limit).ToList());

        public ValueTask<IReadOnlyList<WireGcMessage>> ReadAsync(Guid gcId, long after, long editAfter, long afterEv, int limit, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<WireGcMessage>>(Messages.Where(m => m.N > after).Take(limit).ToList());
    }

    private sealed class FixedCharter(string text) : ISoulCharterSource
    {
        public ValueTask<string?> ReadCharterAsync(Guid agentId, CancellationToken cancellationToken) => ValueTask.FromResult<string?>(text);
    }
}
