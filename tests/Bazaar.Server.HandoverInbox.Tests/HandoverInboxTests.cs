using System.Collections.Immutable;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.ReaderSessions;
using Bazaar.Server.Security.Taint;

namespace Bazaar.Server.HandoverInbox.Tests;

public sealed class HandoverInboxTests
{
    private static readonly Guid _agent = Guid.Parse("00000000-0000-0000-0000-0000000000c1");
    private static readonly Guid _handover = Guid.Parse("00000000-0000-0000-0000-0000000000d1");

    private static TurnContextRequest Request(params InboxItemRef[] refs) =>
        new(_agent, Guid.NewGuid(), TurnRole.Actor, InboxKind.Handover, [], InboxRefs: refs);

    [Fact]
    public async Task An_accepted_handover_wakes_the_actor_with_one_handover_row_that_holds_only_the_id()
    {
        var inbox = new Recording();

        Assert.True(await new InboxHandoverNotifier(inbox).NotifyAcceptedAsync(_handover, _agent, TestContext.Current.CancellationToken));

        var row = Assert.Single(inbox.Items);
        Assert.Equal(_agent, row.AgentId);
        Assert.Equal(InboxKind.Handover, row.Kind);
        Assert.Equal($"handover:{_handover:D}", row.SourceRef);
        Assert.Null(row.GcId);
    }

    [Fact]
    public async Task The_same_handover_is_queued_once()
    {
        var inbox = new Recording();
        var notifier = new InboxHandoverNotifier(inbox);

        await notifier.NotifyAcceptedAsync(_handover, _agent, TestContext.Current.CancellationToken);

        Assert.False(await notifier.NotifyAcceptedAsync(_handover, _agent, TestContext.Current.CancellationToken));
        Assert.Single(inbox.Items);
    }

    [Fact]
    public async Task The_context_carries_the_delivered_block_for_the_handover_that_woke_the_turn()
    {
        var delivery = new FakeDelivery(new ActorHandoverDeliveryResult.Delivered(
            _handover, "mail_triage", "category: invoice", ImmutableArray<Guid>.Empty, new SessionTaint(TaintState.Clean, [])));

        var items = await new HandoverContextSource(delivery).ReadAsync(
            Request(new InboxItemRef(InboxKind.Handover, $"handover:{_handover:D}", null, null)), TestContext.Current.CancellationToken);

        var item = Assert.Single(items);
        Assert.Equal("category: invoice", item.Text);
        Assert.Equal(ContextSection.Inbox, item.Section);
        Assert.Equal((_handover, _agent.ToString("D")), delivery.Calls.Single());
    }

    [Fact]
    public async Task The_source_delivers_only_the_woken_handover_and_never_sweeps_the_pending_ones()
    {
        var delivery = new FakeDelivery(new ActorHandoverDeliveryResult.Delivered(
            _handover, "mail_triage", "category: invoice", ImmutableArray<Guid>.Empty, new SessionTaint(TaintState.Clean, [])));

        await new HandoverContextSource(delivery).ReadAsync(
            Request(new InboxItemRef(InboxKind.Handover, $"handover:{_handover:D}", null, null)), TestContext.Current.CancellationToken);

        Assert.Single(delivery.Calls);
        Assert.Empty(delivery.PendingCalls);
    }

    [Fact]
    public async Task A_refused_delivery_adds_a_note_with_the_reason_and_no_payload()
    {
        var delivery = new FakeDelivery(new ActorHandoverDeliveryResult.Refused(_handover, HandoverDeliveryRefusal.NotAccepted));

        var items = await new HandoverContextSource(delivery).ReadAsync(
            Request(new InboxItemRef(InboxKind.Handover, $"handover:{_handover:D}", null, null)), TestContext.Current.CancellationToken);

        Assert.Contains("NotAccepted", Assert.Single(items).Text);
    }

    [Fact]
    public async Task Without_the_reader_sessions_module_the_source_adds_nothing()
    {
        var items = await new HandoverContextSource(null).ReadAsync(
            Request(new InboxItemRef(InboxKind.Handover, $"handover:{_handover:D}", null, null)), TestContext.Current.CancellationToken);

        Assert.Empty(items);
    }

    [Fact]
    public async Task Other_kinds_and_malformed_refs_are_ignored()
    {
        var delivery = new FakeDelivery(null!);

        var items = await new HandoverContextSource(delivery).ReadAsync(
            Request(
                new InboxItemRef(InboxKind.Mention, null, Guid.NewGuid(), 1),
                new InboxItemRef(InboxKind.Handover, "handover:not-a-guid", null, null),
                new InboxItemRef(InboxKind.Handover, null, null, null)),
            TestContext.Current.CancellationToken);

        Assert.Empty(items);
        Assert.Empty(delivery.Calls);
    }

    private sealed class FakeDelivery(ActorHandoverDeliveryResult result) : IActorHandoverDelivery
    {
        public List<(Guid Id, string Agent)> Calls { get; } = [];

        public List<(string Agent, int Limit)> PendingCalls { get; } = [];

        public Task<ActorHandoverDeliveryResult> DeliverAsync(Guid handoverId, string actorAgentId, CancellationToken ct)
        {
            Calls.Add((handoverId, actorAgentId));
            return Task.FromResult(result);
        }

        public Task<IReadOnlyList<ActorHandoverDeliveryResult.Delivered>> DeliverPendingAsync(string actorAgentId, int limit, CancellationToken ct)
        {
            PendingCalls.Add((actorAgentId, limit));
            return Task.FromResult<IReadOnlyList<ActorHandoverDeliveryResult.Delivered>>([]);
        }
    }

    private sealed class Recording : IInboxStore
    {
        public List<InboxEnqueue> Items { get; } = [];

        public Task<bool> EnqueueAsync(InboxEnqueue item, CancellationToken ct = default)
        {
            if (Items.Any(i => i.AgentId == item.AgentId && i.Kind == item.Kind && i.SourceRef == item.SourceRef))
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
