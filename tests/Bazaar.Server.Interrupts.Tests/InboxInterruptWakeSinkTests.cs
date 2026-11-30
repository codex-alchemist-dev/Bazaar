using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Inbox;

namespace Bazaar.Server.Interrupts.Tests;

public sealed class InboxInterruptWakeSinkTests
{
    [Fact]
    public async Task A_pushed_frame_becomes_one_highest_priority_interrupt_row_keyed_by_the_frame()
    {
        var inbox = new Recording();
        var frame = new InterruptFrame(
            Guid.NewGuid(), Guid.NewGuid(), null, InterruptSource.Owner, "do this now", Guid.NewGuid(),
            InterruptFrameState.Active, DateTimeOffset.UnixEpoch, null, 1);

        await new InboxInterruptWakeSink(inbox).OnPushedAsync(frame, TestContext.Current.CancellationToken);

        var row = Assert.Single(inbox.Items);
        Assert.Equal(frame.AgentId, row.AgentId);
        Assert.Equal(InboxKind.Interrupt, row.Kind);
        Assert.Equal(0, row.Priority);
        Assert.Equal(frame.GcId, row.GcId);
        Assert.Equal($"interrupt:{frame.Id:D}", row.SourceRef);
        Assert.DoesNotContain("do this now", row.SourceRef);
    }

    private sealed class Recording : IInboxStore
    {
        public List<InboxEnqueue> Items { get; } = [];

        public Task<bool> EnqueueAsync(InboxEnqueue item, CancellationToken ct = default)
        {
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
