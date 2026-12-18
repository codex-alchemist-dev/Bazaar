using Bazaar.Contracts.Gc;
using Bazaar.Contracts.Wire;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Gc.Consumers;
using Bazaar.Server.Gc.Members;
using Bazaar.Server.Gc.Model;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Wire.Sync;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.GcDigest.Tests;

public sealed class DigestTests
{
    private static readonly Guid _gc = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid _human = Guid.Parse("00000000-0000-0000-0000-0000000000b1");
    private static readonly Guid _agentA = Guid.Parse("00000000-0000-0000-0000-0000000000c1");
    private static readonly Guid _agentB = Guid.Parse("00000000-0000-0000-0000-0000000000c2");
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 5, 10, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _digestAt = new(2026, 11, 30, 6, 0, 0, TimeSpan.Zero);

    private static GcMembershipSnapshot Snapshot(string type = "general", DateTimeOffset? archived = null, GcMemberRole agentBRole = GcMemberRole.Member) =>
        new(
            new GcRecord(_gc, null, type, archived),
            10,
            [
                new GcMemberRecord(_gc, _human, PrincipalKind.Human, GcMemberRole.Member, 0, null),
                new GcMemberRecord(_gc, _agentA, PrincipalKind.Agent, GcMemberRole.Member, 0, null),
                new GcMemberRecord(_gc, _agentB, PrincipalKind.Agent, agentBRole, 0, null),
            ]);

    private static WireGcMessage Message(Guid author, long n = 5, params Guid[] mentions) =>
        new(_gc, n, n, Guid.NewGuid(), author, "hello", _now, false, mentions, null);

    [Fact]
    public void An_unmentioned_human_message_is_a_digest_row_for_each_other_agent_member()
    {
        var rows = GcDigestPlanner.Plan(Snapshot(), Message(_human), _now, _digestAt);

        Assert.Equal(2, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.Equal(InboxKind.GcDigest, r.Kind);
            Assert.Equal(_gc, r.GcId);
            Assert.Equal(5, r.GcSeq);
            Assert.Equal(_digestAt, r.DueAt);
        });
    }

    [Fact]
    public void A_mentioned_agent_gets_no_digest_row_because_the_mention_has_its_own_wake()
    {
        var rows = GcDigestPlanner.Plan(Snapshot(), Message(_human, 5, _agentA), _now, _digestAt);

        Assert.Equal(_agentB, Assert.Single(rows).AgentId);
    }

    [Fact]
    public void An_agent_message_writes_no_row_so_agents_cannot_loop_through_the_digest()
    {
        Assert.Empty(GcDigestPlanner.Plan(Snapshot(), Message(_agentA), _now, _digestAt));
    }

    [Theory]
    [InlineData("thinking")]
    [InlineData("ward")]
    [InlineData("vent")]
    [InlineData("brainstorm")]
    public void Private_and_run_scoped_gc_types_write_no_row(string type)
    {
        Assert.Empty(GcDigestPlanner.Plan(Snapshot(type), Message(_human), _now, _digestAt));
    }

    [Fact]
    public void An_archived_gc_and_an_observer_write_no_row()
    {
        Assert.Empty(GcDigestPlanner.Plan(Snapshot(archived: _now), Message(_human), _now, _digestAt));
        Assert.Equal(_agentA, Assert.Single(GcDigestPlanner.Plan(Snapshot(agentBRole: GcMemberRole.Observer), Message(_human), _now, _digestAt)).AgentId);
    }

    [Fact]
    public void A_dm_message_wakes_the_agent_now_as_a_mention_or_dm()
    {
        var rows = GcDigestPlanner.Plan(Snapshot("dm"), Message(_human), _now, _digestAt);

        Assert.All(rows, r =>
        {
            Assert.Equal(InboxKind.Mention, r.Kind);
            Assert.Equal(_now, r.DueAt);
        });
    }

    [Fact]
    public void The_next_digest_is_the_next_multiple_of_the_interval()
    {
        var cadence = new IntervalDigestCadence(TimeSpan.FromHours(2));

        Assert.Equal(new DateTimeOffset(2026, 11, 30, 6, 0, 0, TimeSpan.Zero), cadence.NextDigestAt(new DateTimeOffset(2026, 11, 30, 5, 10, 0, TimeSpan.Zero)));
        // Exactly on a boundary, the next one is a full interval later.
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero), cadence.NextDigestAt(new DateTimeOffset(2026, 11, 30, 6, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public async Task An_unmentioned_human_message_reaches_the_agent_through_the_digest_once()
    {
        var inbox = new RecordingInbox();
        var producer = Producer(inbox, [Message(_human, 5), Message(_human, 6)]);

        // The first notification for a GC starts its cursor just before that message.
        await producer.ProcessAsync(_gc, 5, TestContext.Current.CancellationToken);
        await producer.ProcessAsync(_gc, 6, TestContext.Current.CancellationToken);
        await producer.ProcessAsync(_gc, 6, TestContext.Current.CancellationToken);

        var forA = inbox.Items.Where(i => i.AgentId == _agentA).ToList();
        Assert.Equal([5L, 6L], forA.Select(i => i.GcSeq!.Value).Order());
        Assert.All(forA, i => Assert.Equal(InboxKind.GcDigest, i.Kind));
        Assert.Equal(4, inbox.Items.Count);
    }

    [Fact]
    public async Task A_message_older_than_the_first_notification_is_not_enqueued()
    {
        var inbox = new RecordingInbox();
        var producer = Producer(inbox, [Message(_human, 2), Message(_human, 7)]);

        await producer.ProcessAsync(_gc, 7, TestContext.Current.CancellationToken);

        Assert.DoesNotContain(inbox.Items, i => i.GcSeq == 2);
        Assert.Contains(inbox.Items, i => i.GcSeq == 7);
    }

    [Fact]
    public void The_producer_reads_through_the_agent_context_reader_so_quarantined_messages_never_make_a_row()
    {
        // #1890: the agent-context reader filters quarantined events in SQL, before the page limit, and keeps them out after edits.
        var parameters = typeof(GcDigestProducer).GetConstructors().Single().GetParameters();

        Assert.Contains(parameters, p => p.ParameterType == typeof(IGcAgentContextReader));
        Assert.DoesNotContain(parameters, p => p.ParameterType == typeof(IGcStreamSource));
    }

    [Fact]
    public async Task A_digest_turn_is_told_which_gcs_have_news_by_range_and_count_with_no_message_text()
    {
        var other = Guid.Parse("00000000-0000-0000-0000-0000000000a2");
        var request = new TurnContextRequest(
            _agentA, Guid.NewGuid(), TurnRole.Actor, InboxKind.GcDigest, [],
            InboxRefs:
            [
                new InboxItemRef(InboxKind.GcDigest, null, _gc, 5),
                new InboxItemRef(InboxKind.GcDigest, null, _gc, 9),
                new InboxItemRef(InboxKind.GcDigest, null, other, 2),
                new InboxItemRef(InboxKind.Mention, null, _gc, 11),
            ]);

        var item = Assert.Single(await new DigestContextSource().ReadAsync(request, TestContext.Current.CancellationToken));

        Assert.Contains($"GC {_gc:D}: 2 message(s), seq 5-9", item.Text);
        Assert.Contains($"GC {other:D}: 1 message(s), seq 2-2", item.Text);
        Assert.DoesNotContain("11", item.Text);
        Assert.Empty(await new DigestContextSource().ReadAsync(request with { InboxRefs = null }, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_freehand_digest_gives_the_counts_without_advice()
    {
        var request = new TurnContextRequest(Guid.NewGuid(), Guid.NewGuid(), TurnRole.Actor, "inbox", [], InboxRefs: [new InboxItemRef(InboxKind.GcDigest, null, _gc, 5)])
        {
            Profile = HarnessProfile.Freehand,
        };

        var item = Assert.Single(await new DigestContextSource().ReadAsync(request, TestContext.Current.CancellationToken));

        Assert.Contains($"GC {_gc:D}: 1 message(s), seq 5-5", item.Text);
        Assert.DoesNotContain("you need not reply", item.Text);
    }

    [Fact]
    public async Task A_restart_catches_up_messages_written_while_the_server_was_down()
    {
        var cursors = new MemoryCursors();
        var inbox = new RecordingInbox();
        var before = Producer(inbox, [Message(_human, 5)], cursors);
        await before.ProcessAsync(_gc, 5, TestContext.Current.CancellationToken);
        Assert.Equal(5, await cursors.GetAsync(GcDigestProducer.ConsumerName, _gc, TestContext.Current.CancellationToken));

        // The server is down; messages 6 and 7 are written. A fresh producer (a new process) has no in-memory state.
        var after = Producer(inbox, [Message(_human, 5), Message(_human, 6), Message(_human, 7)], cursors);
        await after.CatchUpAsync(TestContext.Current.CancellationToken);

        Assert.Equal([5L, 6L, 7L], inbox.Items.Where(i => i.AgentId == _agentA).Select(i => i.GcSeq!.Value).Order());
        Assert.Equal(7, await cursors.GetAsync(GcDigestProducer.ConsumerName, _gc, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_gc_with_no_stored_cursor_is_read_from_the_start_but_only_inside_the_catch_up_window()
    {
        var old = new WireGcMessage(_gc, 2, 2, Guid.NewGuid(), _human, "old", _now.AddDays(-30), false, [], null);
        var inbox = new RecordingInbox();
        var producer = Producer(inbox, [old, Message(_human, 3)], new MemoryCursors());

        await producer.ProcessAsync(_gc, 3, TestContext.Current.CancellationToken);

        Assert.DoesNotContain(inbox.Items, i => i.GcSeq == 2);
        Assert.Contains(inbox.Items, i => i.GcSeq == 3);
    }

    [Fact]
    public async Task A_failed_pass_leaves_the_stored_cursor_so_the_next_pass_repeats_it()
    {
        var cursors = new MemoryCursors();
        var inbox = new RecordingInbox { FailOnce = true };
        var producer = Producer(inbox, [Message(_human, 5)], cursors);

        await Assert.ThrowsAsync<InvalidOperationException>(() => producer.ProcessAsync(_gc, 5, TestContext.Current.CancellationToken));
        Assert.Equal(0, await cursors.GetAsync(GcDigestProducer.ConsumerName, _gc, TestContext.Current.CancellationToken));

        await producer.ProcessAsync(_gc, 5, TestContext.Current.CancellationToken);
        Assert.Contains(inbox.Items, i => i.GcSeq == 5);
        Assert.Equal(5, await cursors.GetAsync(GcDigestProducer.ConsumerName, _gc, TestContext.Current.CancellationToken));
    }

    private static GcDigestProducer Producer(RecordingInbox inbox, IReadOnlyList<WireGcMessage> messages, IConsumerCursorStore? cursors = null) =>
        new(
            new NoNotifications(),
            new FixedStream(messages),
            new FixedMemberships(Snapshot()),
            inbox,
            new FixedCadence(_digestAt),
            new GcDigestOptions(),
            new FakeTimeProvider(_now),
            NullLogger<GcDigestProducer>.Instance,
            cursors);

    private sealed class FixedCadence(DateTimeOffset at) : IDigestCadence
    {
        public DateTimeOffset NextDigestAt(DateTimeOffset now) => at;
    }

    private sealed class FixedMemberships(GcMembershipSnapshot snapshot) : IGcMembershipSource
    {
        public Task<GcMembershipSnapshot?> LoadAsync(Guid gcId, CancellationToken ct) => Task.FromResult<GcMembershipSnapshot?>(snapshot);
    }

    private sealed class NoNotifications : IGcNotificationSource
    {
        public async IAsyncEnumerable<GcNotification> ReadAllAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            yield break;
        }
    }

    private sealed class FixedStream(IReadOnlyList<WireGcMessage> messages) : IGcAgentContextReader
    {
        public ValueTask<IReadOnlyList<WireGcMessage>> ReadAsync(Guid gcId, long after, long editAfter, long afterEv, int limit, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<WireGcMessage>>(messages.Where(m => m.N > after).ToList());

        public ValueTask<IReadOnlyList<WireGcMessage>> ReadTailAsync(Guid gcId, int limit, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<WireGcMessage>>(messages);
    }

    private sealed class MemoryCursors : IConsumerCursorStore
    {
        private readonly Dictionary<(string, Guid), long> _rows = [];

        public Task<long> GetAsync(string consumer, Guid gcId, CancellationToken ct) =>
            Task.FromResult(_rows.GetValueOrDefault((consumer, gcId)));

        public Task<long> AdvanceAsync(string consumer, Guid gcId, long seq, CancellationToken ct) =>
            Task.FromResult(_rows[(consumer, gcId)] = Math.Max(_rows.GetValueOrDefault((consumer, gcId)), seq));

        public Task<IReadOnlyList<Guid>> ListGcIdsAsync(string consumer, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Guid>>(_rows.Keys.Where(k => k.Item1 == consumer).Select(k => k.Item2).ToList());
    }

    private sealed class RecordingInbox : IInboxStore
    {
        public List<InboxEnqueue> Items { get; } = [];

        public bool FailOnce { get; set; }

        public Task<bool> EnqueueAsync(InboxEnqueue item, CancellationToken ct = default)
        {
            if (FailOnce)
            {
                FailOnce = false;
                throw new InvalidOperationException("store down");
            }

            // The real store dedupes on (agent, gc, seq, kind); so does this one.
            if (Items.Any(i => i.AgentId == item.AgentId && i.GcId == item.GcId && i.GcSeq == item.GcSeq && i.Kind == item.Kind))
                return Task.FromResult(false);
            Items.Add(item);
            return Task.FromResult(true);
        }

        public Task<IReadOnlyList<InboxRow>> PeekDueAsync(Guid agentId, int limit, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<DueAgent>> PeekDueAgentsAsync(int limit, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<InboxRow>> ClaimAsync(Guid agentId, string holder, int limit, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Guid>> ClaimByIdAsync(Guid agentId, string holder, IReadOnlyCollection<Guid> ids, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> CompleteAsync(string holder, IReadOnlyCollection<Guid> ids, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> ReleaseAsync(string holder, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> CountAsync(Guid agentId, InboxState state, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
