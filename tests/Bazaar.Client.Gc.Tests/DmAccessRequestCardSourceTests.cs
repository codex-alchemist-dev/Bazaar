using System.Text.Json;
using Bazaar.Client.Gc;
using Bazaar.Contracts.Gc;

namespace Bazaar.Client.Gc.Tests;

public class DmAccessRequestCardSourceTests
{
    private sealed class FixedSource(DmAccessRequestCard card) : IDmAccessRequestCardSource
    {
        public DmAccessCardAction? Last { get; private set; }

        public Task<IReadOnlyList<DmAccessRequestCard>> ListPendingAsync(Guid gcId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DmAccessRequestCard>>([card]);

        public Task<DmAccessRequestCard> RequestAsync(Guid gcId, CancellationToken cancellationToken = default) => Task.FromResult(card);

        public Task<DmAccessRequestCard> ActAsync(Guid gcId, Guid requestId, DmAccessCardAction action, CancellationToken cancellationToken = default)
        {
            Last = action;
            return Task.FromResult(card with { Status = action == DmAccessCardAction.Approve ? "approved" : "denied" });
        }
    }

    [Fact]
    public async Task A_source_lists_requests_and_acts_on_a_card()
    {
        var card = new DmAccessRequestCard(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "pending", DateTimeOffset.UnixEpoch);
        var source = new FixedSource(card);

        Assert.Equal(card, Assert.Single(await source.ListPendingAsync(card.GcId, TestContext.Current.CancellationToken)));
        var acted = await source.ActAsync(card.GcId, card.Id, DmAccessCardAction.Approve, TestContext.Current.CancellationToken);

        Assert.Equal("approved", acted.Status);
        Assert.Equal(DmAccessCardAction.Approve, source.Last);
    }

    [Fact]
    public void The_reply_round_trips_through_the_shared_json_context_and_the_routes_nest_under_the_dm()
    {
        var gc = Guid.NewGuid();
        var request = Guid.NewGuid();
        var reply = new DmAccessReply("granted", [new DmAccessRequestCard(request, gc, Guid.NewGuid(), "approved", DateTimeOffset.UnixEpoch, Guid.NewGuid(), 7)]);

        var json = JsonSerializer.Serialize(reply, DmAccessJsonContext.Default.DmAccessReply);
        var back = JsonSerializer.Deserialize(json, DmAccessJsonContext.Default.DmAccessReply)!;

        Assert.Contains("\"decidedSeq\":7", json, StringComparison.Ordinal);
        Assert.Equal(7, back.Requests.Single().DecidedSeq);
        Assert.Equal($"/gc/{gc:D}/dm-access/requests/{request:D}/revoke", DmAccessRoutes.Revoke(gc, request));
    }
}
