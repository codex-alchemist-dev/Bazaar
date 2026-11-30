using System.Text.Json;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Council;
using Bazaar.Server.Council.AgentTools;
using Bazaar.Server.Council.Service;
using Bazaar.Server.Council.Tests.Service;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Council.Tests.AgentTools;

/// <summary>Doc 10 Wake and doc 06 vote_request: a vote opens, voters get a request, they cast ballots through the tool.</summary>
public class CouncilBallotToolTests
{
    private static readonly Guid _ada = Guid.NewGuid();
    private static readonly Guid _cal = Guid.NewGuid();
    private static readonly Guid _dot = Guid.NewGuid();
    private static readonly Guid _eve = Guid.NewGuid();

    private sealed class FakeInbox : IInboxStore
    {
        public List<InboxEnqueue> Items { get; } = [];

        public Task<bool> EnqueueAsync(InboxEnqueue item, CancellationToken ct = default)
        {
            if (Items.Any(i => i.AgentId == item.AgentId && i.Kind == item.Kind && i.SourceRef == item.SourceRef))
            {
                return Task.FromResult(false);
            }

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

    private sealed record Rig(CouncilHarness Harness, FakeInbox Inbox, CouncilService Service, CouncilCastBallotTool Tool);

    private static Rig NewRig()
    {
        var h = new CouncilHarness();
        h.AddAgents(_ada.ToString("D"), _cal.ToString("D"), _dot.ToString("D"), _eve.ToString("D"));
        var inbox = new FakeInbox();
        var service = new CouncilService(
            h.Store, h.Events, h.Membership, h.Options, h.Clock, h.Writer, null, null, null, NullLogger<CouncilService>.Instance, null,
            new AgentInboxVoteRequestSink(() => inbox));
        return new Rig(h, inbox, service, new CouncilCastBallotTool(service, h.Store));
    }

    private static Task<Guid> OpenAsync(Rig r) =>
        r.Service.OpenAsync(_ada.ToString("D"), r.Harness.Motion(proposer: _ada.ToString("D")), CancellationToken.None);

    private static async Task<JsonElement> CastAsync(Rig r, Guid agent, Guid voteId, string choice, string reasoning = "This is my reasoning. It has two sentences.")
    {
        var args = JsonSerializer.SerializeToElement(new { vote_id = voteId.ToString("D"), choice, reasoning });
        var json = await r.Tool.ExecuteAsync(args, new ToolCallContext(agent, Guid.NewGuid(), Guid.NewGuid()), CancellationToken.None);
        return JsonElement.Parse(json);
    }

    [Fact]
    public async Task Open_writes_one_vote_request_per_eligible_agent_and_not_for_the_proposer()
    {
        var r = NewRig();
        var voteId = await OpenAsync(r);

        Assert.Equal(3, r.Inbox.Items.Count);
        Assert.All(r.Inbox.Items, i =>
        {
            Assert.Equal(InboxKind.VoteRequest, i.Kind);
            Assert.Equal(AgentInboxVoteRequestSink.SourceRef(voteId, BallotPhase.Independent), i.SourceRef);
            Assert.Equal(InboxPriority.Rank(InboxKind.VoteRequest), i.Priority);
        });
        Assert.Equal(new[] { _cal, _dot, _eve }.Order(), r.Inbox.Items.Select(i => i.AgentId).Order());
    }

    [Fact]
    public async Task A_repeated_request_for_the_same_vote_and_phase_adds_nothing()
    {
        var r = NewRig();
        var voteId = await OpenAsync(r);
        var vote = (await r.Harness.Store.FindVoteAsync(voteId, CancellationToken.None))!;

        await new AgentInboxVoteRequestSink(() => r.Inbox).RequestBallotsAsync(
            new CouncilBallotRequest(voteId, vote.GcId, BallotPhase.Independent, [.. vote.EligibleVoterIds], vote.DeadlineAt), CancellationToken.None);

        Assert.Equal(3, r.Inbox.Items.Count);
    }

    [Fact]
    public async Task Agents_cast_ballots_through_the_tool_and_the_vote_reveals_when_all_are_in()
    {
        var r = NewRig();
        var voteId = await OpenAsync(r);

        Assert.True((await CastAsync(r, _cal, voteId, "yes")).GetProperty("cast").GetBoolean());
        Assert.True((await CastAsync(r, _dot, voteId, "yes")).GetProperty("cast").GetBoolean());
        var vote = (await r.Harness.Store.FindVoteAsync(voteId, CancellationToken.None))!;
        Assert.Equal(VoteState.Collecting, vote.State);
        Assert.Equal(2, (await r.Harness.Store.ListBallotsAsync(voteId, CancellationToken.None)).Count);

        var last = await CastAsync(r, _eve, voteId, "no");
        Assert.Equal("independent", last.GetProperty("phase").GetString());

        vote = (await r.Harness.Store.FindVoteAsync(voteId, CancellationToken.None))!;
        Assert.NotEqual(VoteState.Collecting, vote.State);
        var ballots = await r.Harness.Store.ListBallotsAsync(voteId, CancellationToken.None);
        Assert.Equal(3, ballots.Count);
        Assert.Contains(ballots, b => b.VoterId == _eve.ToString("D") && b.Choice == "no");
    }

    [Fact]
    public async Task The_voter_is_the_calling_agent_and_a_second_ballot_is_refused()
    {
        var r = NewRig();
        var voteId = await OpenAsync(r);

        Assert.True((await CastAsync(r, _cal, voteId, "yes")).GetProperty("cast").GetBoolean());
        var again = await CastAsync(r, _cal, voteId, "no");

        Assert.False(again.GetProperty("cast").GetBoolean());
        var ballots = await r.Harness.Store.ListBallotsAsync(voteId, CancellationToken.None);
        Assert.Single(ballots);
        Assert.Equal(_cal.ToString("D"), ballots[0].VoterId);
    }

    [Fact]
    public async Task The_proposer_a_bad_choice_a_missing_vote_and_bad_arguments_are_refused()
    {
        var r = NewRig();
        var voteId = await OpenAsync(r);

        Assert.False((await CastAsync(r, _ada, voteId, "yes")).GetProperty("cast").GetBoolean());
        Assert.False((await CastAsync(r, _cal, voteId, "maybe")).GetProperty("cast").GetBoolean());
        Assert.False((await CastAsync(r, _cal, Guid.NewGuid(), "yes")).GetProperty("cast").GetBoolean());
        Assert.False((await CastAsync(r, _cal, voteId, "yes", reasoning: " ")).GetProperty("cast").GetBoolean());

        var bad = await r.Tool.ExecuteAsync(JsonSerializer.SerializeToElement("x"), new ToolCallContext(_cal, Guid.NewGuid(), Guid.NewGuid()), CancellationToken.None);
        Assert.False(JsonElement.Parse(bad).GetProperty("cast").GetBoolean());
        Assert.Empty(await r.Harness.Store.ListBallotsAsync(voteId, CancellationToken.None));
    }

    [Fact]
    public async Task A_failing_inbox_does_not_undo_the_open()
    {
        var h = new CouncilHarness();
        h.AddAgents(_ada.ToString("D"), _cal.ToString("D"));
        var service = new CouncilService(
            h.Store, h.Events, h.Membership, h.Options, h.Clock, h.Writer, null, null, null, NullLogger<CouncilService>.Instance, null,
            new ThrowingSink());

        var voteId = await service.OpenAsync(_ada.ToString("D"), h.Motion(proposer: _ada.ToString("D")), CancellationToken.None);

        Assert.Equal(VoteState.Collecting, (await h.Store.FindVoteAsync(voteId, CancellationToken.None))!.State);
    }

    [Fact]
    public void The_tool_definition_names_the_registered_tool()
    {
        Assert.Equal(CouncilToolNames.CastBallot, CouncilCastBallotTool.Definition.Name);
        using var schema = JsonDocument.Parse(CouncilCastBallotTool.Definition.ParametersJsonSchema);
        Assert.Equal("object", schema.RootElement.GetProperty("type").GetString());
    }

    private sealed class ThrowingSink : ICouncilVoteRequestSink
    {
        public Task RequestBallotsAsync(CouncilBallotRequest request, CancellationToken ct) => throw new InvalidOperationException("inbox down");
    }
}
