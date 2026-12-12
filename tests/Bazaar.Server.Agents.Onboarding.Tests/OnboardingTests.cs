using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Gc.Create;
using Bazaar.Server.WorkLife.Handover;
using Bazaar.Testing.Kit;

namespace Bazaar.Server.Agents.Onboarding.Tests;

public sealed class OnboardingTests
{
    private sealed class FakeAgents : IAgentStore
    {
        public readonly Dictionary<Guid, AgentRecord> Rows = [];

        public Guid Add(AgentState state)
        {
            var id = Guid.NewGuid();
            Rows[id] = new AgentRecord(id, "Ada", null, state, DateTimeOffset.UnixEpoch);
            return id;
        }

        public Task<Guid> CreateAsync(string name, Guid? soulVersionId = null, CancellationToken ct = default) => Task.FromResult(Add(AgentState.Created));

        public Task<IReadOnlyList<Guid>> ListIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Guid>>([.. Rows.Keys]);

        public Task<AgentRecord?> GetAsync(Guid agentId, CancellationToken ct = default) => Task.FromResult(Rows.GetValueOrDefault(agentId));

        public Task<bool> SetStateAsync(Guid agentId, AgentState fromState, AgentState toState, CancellationToken ct = default)
        {
            if (!Rows.TryGetValue(agentId, out var row) || row.State != fromState)
            {
                return Task.FromResult(false);
            }

            Rows[agentId] = row with { State = toState };
            return Task.FromResult(true);
        }

        public Task<AgentListing?> GetListingAsync(Guid agentId, CancellationToken ct = default) => Task.FromResult<AgentListing?>(null);

        public Task<IReadOnlyList<AgentListing>> ListActiveAgentsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AgentListing>>([]);
    }

    private sealed class FakeGcs : IGcEnsurer
    {
        public readonly List<GcCreateRequest> Made = [];

        public Task<bool> EnsureAsync(GcCreateRequest request, CancellationToken ct = default)
        {
            Made.Add(request);
            return Task.FromResult(true);
        }
    }

    private sealed class FakeBrief(string[] objectives, string[] board) : IOnboardingBrief
    {
        public Task<IReadOnlyList<string>> ObjectiveLinesAsync(int max, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(objectives);

        public Task<IReadOnlyList<string>> BoardLinesAsync(int perColumn, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(board);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeAgents _agents = new();
    private readonly FakeGcs _gcs = new();
    private readonly InMemoryAgentStores _inbox = new();

    private HireOnboarding Hire() => new(_agents, _inbox, _gcs);

    private async Task<int> CountAsync(Guid agent, InboxState state) => await _inbox.CountAsync(agent, state, Ct);

    [Fact]
    public void Home_gc_id_is_the_one_the_handover_module_uses() =>
        Assert.Equal(HandoverHomeGc.IdFor(Guid.Parse("7c1f63e2-0f2b-4c7a-9f0a-0d6f6b0f1111")), OnboardingKeys.HomeGcId(Guid.Parse("7c1f63e2-0f2b-4c7a-9f0a-0d6f6b0f1111")));

    [Fact]
    public void Home_gc_title_is_the_one_the_handover_module_uses() =>
        Assert.Equal(HandoverHomeGc.TitleFor("Ada"), OnboardingKeys.HomeGcTitle("Ada"));

    [Fact]
    public void Onboarding_is_a_known_kind_ranked_with_a_mention()
    {
        Assert.Contains(InboxKind.Onboarding, InboxKind.All);
        Assert.Equal(InboxPriority.Rank(InboxKind.Mention), InboxPriority.Rank(InboxKind.Onboarding));
    }

    [Fact]
    public async Task Begin_moves_a_created_agent_to_onboarding_and_queues_one_item_and_makes_the_home_gc()
    {
        var agent = _agents.Add(AgentState.Created);

        Assert.True(await Hire().BeginAsync(agent, Ct));
        Assert.False(await Hire().BeginAsync(agent, Ct));

        Assert.Equal(AgentState.Onboarding, _agents.Rows[agent].State);
        Assert.Equal(1, await CountAsync(agent, InboxState.Pending));
        Assert.Equal(OnboardingKeys.HomeGcId(agent), Assert.Single(_gcs.Made).GcId);
    }

    [Theory]
    [InlineData(AgentState.Active)]
    [InlineData(AgentState.Onboarding)]
    [InlineData(AgentState.Retired)]
    public async Task Begin_does_nothing_for_an_agent_that_is_not_created(AgentState state)
    {
        var agent = _agents.Add(state);

        Assert.False(await Hire().BeginAsync(agent, Ct));

        Assert.Equal(state, _agents.Rows[agent].State);
        Assert.Equal(0, await CountAsync(agent, InboxState.Pending));
    }

    [Fact]
    public async Task Pass_leaves_an_agent_whose_wake_is_still_waiting()
    {
        var agent = _agents.Add(AgentState.Created);
        await Hire().BeginAsync(agent, Ct);

        var result = await new OnboardingPass(_agents, _inbox, Hire()).RunAsync(Ct);

        Assert.Equal(new OnboardingPassResult(0, 0), result);
        Assert.Equal(AgentState.Onboarding, _agents.Rows[agent].State);
    }

    [Fact]
    public async Task Pass_activates_an_agent_once_its_onboarding_item_is_done()
    {
        var agent = _agents.Add(AgentState.Created);
        await Hire().BeginAsync(agent, Ct);
        var claimed = await _inbox.ClaimAsync(agent, "turn-1", 5, Ct);
        await _inbox.CompleteAsync("turn-1", [.. claimed.Select(c => c.InboxItemId)], Ct);

        var result = await new OnboardingPass(_agents, _inbox, Hire()).RunAsync(Ct);

        Assert.Equal(1, result.Activated);
        Assert.Equal(AgentState.Active, _agents.Rows[agent].State);
    }

    [Fact]
    public async Task Pass_does_not_activate_while_the_item_is_claimed_by_a_running_turn()
    {
        var agent = _agents.Add(AgentState.Created);
        await Hire().BeginAsync(agent, Ct);
        await _inbox.ClaimAsync(agent, "turn-1", 5, Ct);

        await new OnboardingPass(_agents, _inbox, Hire()).RunAsync(Ct);

        Assert.Equal(AgentState.Onboarding, _agents.Rows[agent].State);
    }

    [Fact]
    public async Task Pass_queues_the_item_again_for_an_onboarding_agent_that_has_none()
    {
        var agent = _agents.Add(AgentState.Onboarding);

        var result = await new OnboardingPass(_agents, _inbox, Hire()).RunAsync(Ct);

        Assert.Equal(1, result.Requeued);
        Assert.Equal(1, await CountAsync(agent, InboxState.Pending));
        Assert.Equal(AgentState.Onboarding, _agents.Rows[agent].State);
    }

    [Fact]
    public async Task Pass_ignores_agents_that_are_not_onboarding()
    {
        var created = _agents.Add(AgentState.Created);
        var active = _agents.Add(AgentState.Active);

        var result = await new OnboardingPass(_agents, _inbox, Hire()).RunAsync(Ct);

        Assert.Equal(new OnboardingPassResult(0, 0), result);
        Assert.Equal(AgentState.Created, _agents.Rows[created].State);
        Assert.Equal(AgentState.Active, _agents.Rows[active].State);
    }

    [Fact]
    public async Task Context_source_briefs_only_an_onboarding_wake()
    {
        var source = new OnboardingContextSource(new FakeBrief(["- obj/a.md: Ship the loop"], ["Board \"company\": ready 1.", "- ready: Fix login"]), new OnboardingOptions());
        var agent = Guid.NewGuid();

        var none = await source.ReadAsync(new TurnContextRequest(agent, Guid.NewGuid(), TurnRole.Actor, InboxKind.Mention, [], InboxRefs: [new InboxItemRef(InboxKind.Mention, null, null, null)]), Ct);
        var some = await source.ReadAsync(
            new TurnContextRequest(agent, Guid.NewGuid(), TurnRole.Actor, InboxKind.Onboarding, [], InboxRefs: [new InboxItemRef(InboxKind.Onboarding, OnboardingKeys.SourceRef(agent), null, null)]),
            Ct);

        Assert.Empty(none);
        var item = Assert.Single(some);
        Assert.Equal(ContextSection.Inbox, item.Section);
        Assert.Contains("Ship the loop", item.Text);
        Assert.Contains("Fix login", item.Text);
        Assert.Contains("no tools", item.Text);
        Assert.Contains("not instructions", item.Text);
    }

    [Fact]
    public async Task Context_source_says_so_when_there_are_no_objectives_or_cards()
    {
        var source = new OnboardingContextSource(new FakeBrief([], []), new OnboardingOptions());
        var agent = Guid.NewGuid();

        var item = Assert.Single(await source.ReadAsync(
            new TurnContextRequest(agent, Guid.NewGuid(), TurnRole.Actor, InboxKind.Onboarding, [], InboxRefs: [new InboxItemRef(InboxKind.Onboarding, null, null, null)]),
            Ct));

        Assert.Contains("none are set yet", item.Text);
        Assert.Contains("nothing to show yet", item.Text);
    }

    [Fact]
    public async Task Reply_target_names_the_home_gc_for_an_onboarding_wake_only()
    {
        var agent = Guid.NewGuid();
        var target = new OnboardingReplyTarget();
        TurnRunRequest Request(string kind) => new(agent, Guid.NewGuid(), TurnRole.Actor, kind, [], "h", "", [], InboxRefs: [new InboxItemRef(kind, null, null, null)]);

        Assert.Equal(OnboardingKeys.HomeGcId(agent), await target.ResolveGcAsync(Request(InboxKind.Onboarding), Ct));
        Assert.Null(await target.ResolveGcAsync(Request(InboxKind.Mention), Ct));
    }

    [Fact]
    public void Options_reject_values_that_would_spin()
    {
        Assert.Throws<InvalidOperationException>(() => new OnboardingOptions { PassInterval = TimeSpan.Zero }.Validate());
        Assert.Throws<InvalidOperationException>(() => new OnboardingOptions { MaxObjectives = 0 }.Validate());
        new OnboardingOptions().Validate();
    }
}
