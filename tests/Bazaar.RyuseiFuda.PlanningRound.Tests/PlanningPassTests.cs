using Bazaar.RyuseiFuda.Orrery;
using Bazaar.RyuseiFuda.PlanningRound;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.RyuseiFuda.PlanningRound.Tests;

public sealed class PlanningPassTests
{
    private sealed class FakeWorld : IPlanningWorld
    {
        public readonly List<PlannerCandidate> Planners = [];
        public readonly List<RyuseiTriggerState> States = [];
        public readonly List<(Guid Agent, Guid[] Participants, TimeSpan Every, string Purpose)> Created = [];
        public bool Accept = true;
        public string[] RolesAsked = [];

        public Task<IReadOnlyList<PlannerCandidate>> ListActiveAgentsAsync(IReadOnlyCollection<string> roles, CancellationToken ct)
        {
            RolesAsked = [.. roles];
            return Task.FromResult<IReadOnlyList<PlannerCandidate>>(Planners);
        }

        public Task<IReadOnlyList<RyuseiTriggerState>> TriggerStatesAsync(Guid agentId, string purpose, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<RyuseiTriggerState>>(States);

        public Task<bool> CreateAsync(Guid plannerId, IReadOnlyList<Guid> participantIds, TimeSpan every, string purpose, DateTimeOffset now, CancellationToken ct)
        {
            Created.Add((plannerId, [.. participantIds], every, purpose));
            return Task.FromResult(Accept);
        }
    }

    private static (PlanningPass Pass, FakeWorld World) Make(PlanningOptions? options = null)
    {
        var world = new FakeWorld();
        return (new PlanningPass(world, options ?? new PlanningOptions { Enabled = true }, new FakeTimeProvider()), world);
    }

    [Fact]
    public async Task No_planner_creates_nothing()
    {
        var (pass, world) = Make();
        Assert.Equal(PlanningOutcome.NoPlanner, await pass.RunAsync(TestContext.Current.CancellationToken));
        Assert.Empty(world.Created);
        Assert.Equal(["Architect"], world.RolesAsked);
    }

    [Fact]
    public async Task The_oldest_planner_gets_one_trigger_with_the_configured_interval()
    {
        var (pass, world) = Make(new PlanningOptions { Enabled = true, Every = TimeSpan.FromHours(2), PlannerRole = "Lead" });
        var older = Guid.NewGuid();
        world.Planners.Add(new PlannerCandidate(Guid.NewGuid(), new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero), "lead"));
        world.Planners.Add(new PlannerCandidate(older, new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), "Lead"));

        Assert.Equal(PlanningOutcome.Created, await pass.RunAsync(TestContext.Current.CancellationToken));
        var made = Assert.Single(world.Created);
        Assert.Equal(older, made.Agent);
        Assert.Empty(made.Participants);
        Assert.Equal(TimeSpan.FromHours(2), made.Every);
        Assert.Equal(PlanningOptions.Purpose, made.Purpose);
        Assert.Equal(["Lead"], world.RolesAsked);
    }

    [Theory]
    [InlineData(RyuseiTriggerState.Active)]
    [InlineData(RyuseiTriggerState.Paused)]
    [InlineData(RyuseiTriggerState.Cancelled)]
    public async Task A_live_paused_or_cancelled_trigger_is_left_alone(RyuseiTriggerState state)
    {
        var (pass, world) = Make();
        world.Planners.Add(new PlannerCandidate(Guid.NewGuid(), DateTimeOffset.UnixEpoch, "Architect"));
        world.States.Add(state);
        Assert.Equal(PlanningOutcome.Present, await pass.RunAsync(TestContext.Current.CancellationToken));
        Assert.Empty(world.Created);
    }

    [Fact]
    public async Task An_expired_trigger_is_replaced()
    {
        var (pass, world) = Make();
        world.Planners.Add(new PlannerCandidate(Guid.NewGuid(), DateTimeOffset.UnixEpoch, "Architect"));
        world.States.Add(RyuseiTriggerState.Expired);
        Assert.Equal(PlanningOutcome.Created, await pass.RunAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_refusal_is_reported_and_changes_nothing_else()
    {
        var (pass, world) = Make();
        world.Planners.Add(new PlannerCandidate(Guid.NewGuid(), DateTimeOffset.UnixEpoch, "Architect"));
        world.Accept = false;
        Assert.Equal(PlanningOutcome.Refused, await pass.RunAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Participants_are_the_other_agents_of_the_listed_roles_oldest_first_and_capped()
    {
        var (pass, world) = Make(new PlanningOptions { Enabled = true, ParticipantRoles = ["Backend Engineer", "reviewer"], MaxParticipants = 2 });
        var planner = Guid.NewGuid();
        var b1 = Guid.NewGuid();
        var b2 = Guid.NewGuid();
        var r1 = Guid.NewGuid();
        var day = (int d) => new DateTimeOffset(2026, 12, d, 0, 0, 0, TimeSpan.Zero);
        world.Planners.AddRange(
        [
            new PlannerCandidate(planner, day(1), "Architect"),
            new PlannerCandidate(r1, day(4), "Reviewer"),
            new PlannerCandidate(b2, day(3), "Backend Engineer"),
            new PlannerCandidate(b1, day(2), "backend engineer"),
        ]);

        await pass.RunAsync(TestContext.Current.CancellationToken);

        var made = Assert.Single(world.Created);
        Assert.Equal(planner, made.Agent);
        Assert.Equal([b1, b2], made.Participants);
        Assert.Equal(["Architect", "Backend Engineer", "reviewer"], world.RolesAsked);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void A_blank_role_is_refused_at_start(string role) =>
        Assert.Throws<InvalidOperationException>(() => new PlanningOptions { PlannerRole = role }.Validate());

    [Fact]
    public void An_interval_below_a_minute_is_refused_at_start() =>
        Assert.Throws<InvalidOperationException>(() => new PlanningOptions { Every = TimeSpan.FromSeconds(30) }.Validate());

    [Fact]
    public async Task A_second_pass_after_the_round_is_made_finds_it_present_and_creates_nothing()
    {
        var (pass, world) = Make();
        world.Planners.Add(new PlannerCandidate(Guid.NewGuid(), DateTimeOffset.UnixEpoch, "Architect"));
        Assert.Equal(PlanningOutcome.Created, await pass.RunAsync(TestContext.Current.CancellationToken));

        world.States.Add(RyuseiTriggerState.Active);
        Assert.Equal(PlanningOutcome.Present, await pass.RunAsync(TestContext.Current.CancellationToken));
        Assert.Single(world.Created);
    }

    [Fact]
    public async Task Planners_created_at_the_same_moment_are_ordered_by_agent_id()
    {
        var (pass, world) = Make();
        var low = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var high = Guid.Parse("00000000-0000-0000-0000-000000000002");
        world.Planners.Add(new PlannerCandidate(high, DateTimeOffset.UnixEpoch, "Architect"));
        world.Planners.Add(new PlannerCandidate(low, DateTimeOffset.UnixEpoch, "Architect"));

        await pass.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(low, Assert.Single(world.Created).Agent);
    }

    [Fact]
    public async Task The_planner_is_never_its_own_participant_even_when_its_role_is_listed()
    {
        var (pass, world) = Make(new PlanningOptions { Enabled = true, ParticipantRoles = ["Architect", "Engineer"] });
        var planner = Guid.NewGuid();
        var engineer = Guid.NewGuid();
        world.Planners.Add(new PlannerCandidate(planner, DateTimeOffset.UnixEpoch, "Architect"));
        world.Planners.Add(new PlannerCandidate(engineer, DateTimeOffset.UnixEpoch.AddMinutes(1), "Engineer"));

        await pass.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal([engineer], Assert.Single(world.Created).Participants);
    }

    [Fact]
    public void The_planning_purpose_carries_the_owner_only_prefix()
    {
        Assert.StartsWith(Bazaar.RyuseiFuda.Orrery.RyuseiAuthority.StandingPlanningPurposePrefix, PlanningOptions.Purpose, StringComparison.Ordinal);
    }
}
