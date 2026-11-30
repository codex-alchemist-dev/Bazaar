using Bazaar.Server.Council;
using Bazaar.Server.Council.Service;

namespace Bazaar.Server.Council.Tests.Service;

public class CouncilDecidedVoteSinkTests
{
    private static readonly CancellationToken _ct = CancellationToken.None;

    [Fact]
    public async Task A_tally_decided_vote_reaches_every_decided_vote_sink_with_the_final_counts()
    {
        var h = new CouncilHarness();
        var first = new RecordingDecidedSink();
        var second = new RecordingDecidedSink();
        h.DecidedVoteSinks.Add(first);
        h.DecidedVoteSinks.Add(second);
        h.AddAgents("ada", "cal", "dot", "eve");
        h.AddOwner();
        var service = h.CreateService();
        var id = await service.OpenAsync("ada", h.Motion(), _ct);

        await service.SubmitBallotAsync(id, "cal", Ballots.Independent("cal", "yes"), _ct);
        await service.SubmitBallotAsync(id, "dot", Ballots.Independent("dot", "yes"), _ct);
        await service.SubmitBallotAsync(id, "eve", Ballots.Independent("eve", "yes"), _ct);

        var vote = Assert.Single(first.Votes);
        Assert.Equal(vote, Assert.Single(second.Votes));
        Assert.Equal(id, vote.VoteId);
        Assert.Equal("tally", vote.DecidedBy);
        Assert.Equal("yes", vote.Choice);
        Assert.Equal(3, vote.FinalCounts["yes"]);
    }

    [Fact]
    public async Task A_failing_decided_vote_sink_never_undoes_the_decision_and_later_sinks_still_run()
    {
        var h = new CouncilHarness();
        var last = new RecordingDecidedSink();
        h.DecidedVoteSinks.Add(new ThrowingDecidedSink());
        h.DecidedVoteSinks.Add(last);
        h.AddAgents("ada", "cal", "dot", "eve");
        h.AddOwner();
        var service = h.CreateService();
        var id = await service.OpenAsync("ada", h.Motion(), _ct);

        await service.SubmitBallotAsync(id, "cal", Ballots.Independent("cal", "yes"), _ct);
        await service.SubmitBallotAsync(id, "dot", Ballots.Independent("dot", "yes"), _ct);
        await service.SubmitBallotAsync(id, "eve", Ballots.Independent("eve", "yes"), _ct);

        Assert.Equal(VoteState.Decided, (await h.Store.FindVoteAsync(id, _ct))!.State);
        Assert.Single(last.Votes);
    }

    private sealed class RecordingDecidedSink : IDecidedVoteSink
    {
        public List<DecidedVote> Votes { get; } = [];

        public Task PublishAsync(DecidedVote vote, CancellationToken ct)
        {
            Votes.Add(vote);
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingDecidedSink : IDecidedVoteSink
    {
        public Task PublishAsync(DecidedVote vote, CancellationToken ct) => throw new InvalidOperationException("boom");
    }
}
