using System.Text.Json;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Council.AgentTools;
using Bazaar.Server.Council.Service;
using Bazaar.Server.Council.Tests.Service;

namespace Bazaar.Server.Council.Tests.GcLine;

/// <summary>Doc 10 "Agent tool to open a vote" [PROPOSED]: the proposer is the calling agent, the GC is the turn's GC, refusals change nothing.</summary>
public class CouncilOpenVoteToolTests
{
    private static readonly Guid _ada = Guid.NewGuid();
    private static readonly Guid _cal = Guid.NewGuid();
    private static readonly Guid _dot = Guid.NewGuid();
    private static readonly string[] _two = ["a", "b"];
    private static readonly string[] _one = ["a"];

    private static (CouncilHarness H, CouncilOpenVoteTool Tool) NewRig()
    {
        var h = new CouncilHarness();
        h.AddAgents(_ada.ToString("D"), _cal.ToString("D"), _dot.ToString("D"));
        return (h, new CouncilOpenVoteTool(h.CreateService(), h.Clock, h.Store));
    }

    private static async Task<JsonElement> RunAsync(CouncilOpenVoteTool tool, object args, Guid? gc)
    {
        var json = await tool.ExecuteAsync(JsonSerializer.SerializeToElement(args), new ToolCallContext(_ada, Guid.NewGuid(), Guid.NewGuid(), 0, gc), CancellationToken.None);
        return JsonElement.Parse(json);
    }

    [Fact]
    public async Task A_yes_no_motion_opens_in_the_turns_GC_with_the_caller_as_proposer()
    {
        var (h, tool) = NewRig();

        var result = await RunAsync(tool, new { subject = "Adopt the checklist" }, h.GcId);

        Assert.True(result.GetProperty("opened").GetBoolean());
        var vote = await h.Store.FindVoteAsync(Guid.Parse(result.GetProperty("vote_id").GetString()!), CancellationToken.None);
        Assert.NotNull(vote);
        Assert.Equal(h.GcId, vote.GcId);
        Assert.Equal(_ada.ToString("D"), vote.ProposerId);
        Assert.Equal("Adopt the checklist", vote.SubjectRef);
        Assert.Equal(VoteKind.ApproveReject, vote.Kind);
        Assert.DoesNotContain(_ada.ToString("D"), vote.EligibleVoterIds);
    }

    [Fact]
    public async Task Options_make_it_an_option_choice_and_one_option_is_refused()
    {
        var (h, tool) = NewRig();

        Assert.True((await RunAsync(tool, new { subject = "Pick", options = _two }, h.GcId)).GetProperty("opened").GetBoolean());
        var refused = await RunAsync(tool, new { subject = "Pick", options = _one }, h.GcId);

        Assert.False(refused.GetProperty("opened").GetBoolean());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(73)]
    public async Task A_deadline_outside_the_range_is_refused(int hours)
    {
        var (h, tool) = NewRig();

        Assert.False((await RunAsync(tool, new { subject = "x", deadline_hours = hours }, h.GcId)).GetProperty("opened").GetBoolean());
    }

    [Fact]
    public async Task A_turn_with_no_chat_and_a_blank_subject_are_refused()
    {
        var (h, tool) = NewRig();

        Assert.False((await RunAsync(tool, new { subject = "x" }, null)).GetProperty("opened").GetBoolean());
        Assert.False((await RunAsync(tool, new { subject = "  " }, h.GcId)).GetProperty("opened").GetBoolean());
    }

    private sealed class FixedLimit(int perDay) : ICouncilOpenLimitSource
    {
        public Task<int> GetOpenVotesPerAgentDayAsync(CancellationToken ct) => Task.FromResult(perDay);
    }

    [Fact]
    public async Task The_per_day_setting_limits_how_many_votes_an_agent_may_open_and_another_agent_is_not_counted()
    {
        var h = new CouncilHarness();
        h.AddAgents(_ada.ToString("D"), _cal.ToString("D"), _dot.ToString("D"));
        var tool = new CouncilOpenVoteTool(h.CreateService(), h.Clock, h.Store, new FixedLimit(2));

        Assert.True((await RunAsync(tool, new { subject = "one" }, h.GcId)).GetProperty("opened").GetBoolean());
        Assert.True((await RunAsync(tool, new { subject = "two" }, h.GcId)).GetProperty("opened").GetBoolean());
        var refused = await RunAsync(tool, new { subject = "three" }, h.GcId);

        Assert.False(refused.GetProperty("opened").GetBoolean());
        Assert.Contains("council.open_votes_per_agent_day", refused.GetProperty("error").GetString(), StringComparison.Ordinal);

        // A day later the window has moved on.
        h.Clock.Now = h.Clock.Now.AddHours(25);
        Assert.True((await RunAsync(tool, new { subject = "three" }, h.GcId)).GetProperty("opened").GetBoolean());
    }
}
