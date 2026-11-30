using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.WorkLife.Scheduler;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.WorkLife.Scheduler.Tests;

/// <summary>
/// The Resting service with fakes (docs/design/06, "Lifecycle"; docs/design/09, "Quota signals"): an agent that cannot wake rests and
/// resumes, a provider block rests it until the gateway says capacity is back, and nobody gets a schedule twice.
/// </summary>
public sealed class AgentRestingServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeAgentStore _agents = new();
    private readonly FakeAvailability _availability = new();
    private readonly FakeProvisioner _provisioner = new();
    private readonly FakeCapacity _capacity = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 30, 4, 0, 0, TimeSpan.Zero));

    private AgentRestingService Service(bool withReader = true) => new(
        new CapacityFeed(),
        new ShiftSchedulerOptions(),
        _time,
        _agents,
        withReader ? _availability : null,
        _provisioner,
        _capacity);

    [Fact]
    public async Task An_active_agent_that_cannot_wake_moves_to_Resting()
    {
        var agent = _agents.Add(AgentState.Active);
        _availability.Set(agent, AgentWakeAvailability.Resting("off shift"));

        var state = await Service().ReconcileAsync(agent, Ct);

        Assert.Equal(AgentState.Resting, state);
        Assert.Equal(AgentState.Resting, _agents.StateOf(agent));
    }

    [Fact]
    public async Task A_resting_agent_that_can_wake_moves_back_to_Active()
    {
        var agent = _agents.Add(AgentState.Resting);

        var state = await Service().ReconcileAsync(agent, Ct);

        Assert.Equal(AgentState.Active, state);
    }

    [Fact]
    public async Task An_agent_finishing_its_work_stays_Active_until_it_has_drained()
    {
        var agent = _agents.Add(AgentState.Active);
        _availability.Set(agent, AgentWakeAvailability.FinishingWork());

        await Service().ReconcileAsync(agent, Ct);

        Assert.Equal(AgentState.Active, _agents.StateOf(agent));
    }

    [Theory]
    [InlineData(AgentState.Created)]
    [InlineData(AgentState.Onboarding)]
    [InlineData(AgentState.Retired)]
    public async Task An_agent_that_is_not_Active_or_Resting_is_left_alone(AgentState state)
    {
        var agent = _agents.Add(state);
        _availability.Set(agent, AgentWakeAvailability.Resting("off shift"));

        Assert.Null(await Service().ReconcileAsync(agent, Ct));
        Assert.Equal(state, _agents.StateOf(agent));
    }

    [Fact]
    public async Task Without_an_availability_reader_nothing_rests()
    {
        var agent = _agents.Add(AgentState.Active);

        Assert.Null(await Service(withReader: false).ReconcileAsync(agent, Ct));
        Assert.Equal(AgentState.Active, _agents.StateOf(agent));
    }

    [Fact]
    public async Task A_rate_limit_blocks_the_agent_until_the_time_given_and_rests_it()
    {
        var agent = _agents.Add(AgentState.Active);
        var until = _time.GetUtcNow().AddMinutes(10);
        _capacity.OnBlock = () => _availability.Set(agent, AgentWakeAvailability.Resting("rate_limited", until));

        await Service().ApplyCapacityAsync(new AgentCapacityChanged(agent.ToString("D"), false, until, QuotaState.RateLimited), Ct);

        Assert.Equal((agent, until, "rate_limited"), Assert.Single(_capacity.Blocks));
        Assert.Equal(AgentState.Resting, _agents.StateOf(agent));
    }

    [Fact]
    public async Task A_block_without_an_end_time_uses_the_fallback_and_a_spend_cap_keeps_its_true_reason()
    {
        var agent = _agents.Add(AgentState.Active);

        await Service().ApplyCapacityAsync(new AgentCapacityChanged(agent.ToString("D"), false, null, QuotaState.SpendCapped), Ct);

        var block = Assert.Single(_capacity.Blocks);
        Assert.Equal("spend_capped", block.Reason);
        Assert.Equal(_time.GetUtcNow() + new ShiftSchedulerOptions().CapacityFallback, block.Until);
    }

    [Fact]
    public async Task Capacity_coming_back_clears_the_block_and_resumes_the_agent()
    {
        var agent = _agents.Add(AgentState.Resting);

        await Service().ApplyCapacityAsync(new AgentCapacityChanged(agent.ToString("D"), true, null, QuotaState.Available), Ct);

        Assert.Equal([agent], _capacity.Cleared);
        Assert.Equal(AgentState.Active, _agents.StateOf(agent));
    }

    [Fact]
    public async Task A_fact_for_an_agent_id_that_is_not_a_guid_is_ignored()
    {
        await Service().ApplyCapacityAsync(new AgentCapacityChanged("not-a-guid", false, null, QuotaState.RateLimited), Ct);

        Assert.Empty(_capacity.Blocks);
    }

    [Fact]
    public async Task A_sweep_gives_a_new_agent_its_schedule_but_not_a_retired_one_and_rests_the_off_shift()
    {
        var hired = _agents.Add(AgentState.Active);
        var retired = _agents.Add(AgentState.Retired);
        _availability.Set(hired, AgentWakeAvailability.Resting("off shift"));

        await Service().SweepOnceAsync(Ct);

        Assert.Equal([hired], _provisioner.Provisioned);
        Assert.DoesNotContain(retired, _provisioner.Provisioned);
        Assert.Equal(AgentState.Resting, _agents.StateOf(hired));
    }

    [Fact]
    public async Task The_sink_queues_only_per_agent_capacity_facts()
    {
        var feed = new CapacityFeed();
        var sink = new QuotaCapacityGatewayEventSink(feed);
        var agent = Guid.NewGuid().ToString("D");

        sink.Publish(new QuotaStateChanged("p", "k", "haiku", QuotaState.RateLimited, null));
        sink.Publish(new AgentCapacityChanged(agent, false, null, QuotaState.RateLimited));

        Assert.True(feed.Reader.TryRead(out var change));
        Assert.Equal(agent, change!.AgentId);
        Assert.False(feed.Reader.TryRead(out _));
    }

    private sealed class FakeAgentStore : IAgentStore
    {
        private readonly Dictionary<Guid, AgentState> _states = [];

        public Guid Add(AgentState state)
        {
            var id = Guid.CreateVersion7();
            _states[id] = state;
            return id;
        }

        public AgentState StateOf(Guid id) => _states[id];

        public Task<Guid> CreateAsync(string name, Guid? soulVersionId = null, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> ListIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Guid>>([.. _states.Keys]);

        public Task<AgentRecord?> GetAsync(Guid agentId, CancellationToken ct = default) => Task.FromResult(
            _states.TryGetValue(agentId, out var s) ? new AgentRecord(agentId, "agent", null, s, DateTimeOffset.UnixEpoch) : null);

        public Task<bool> SetStateAsync(Guid agentId, AgentState fromState, AgentState toState, CancellationToken ct = default)
        {
            if (!_states.TryGetValue(agentId, out var s) || s != fromState)
            {
                return Task.FromResult(false);
            }

            _states[agentId] = toState;
            return Task.FromResult(true);
        }

        public Task<AgentListing?> GetListingAsync(Guid agentId, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<AgentListing>> ListActiveAgentsAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class FakeAvailability : IAgentAvailabilityReader
    {
        private readonly Dictionary<Guid, AgentWakeAvailability> _by = [];

        public void Set(Guid agent, AgentWakeAvailability a) => _by[agent] = a;

        public ValueTask<AgentWakeAvailability> GetAsync(Guid agentId, CancellationToken ct) =>
            ValueTask.FromResult(_by.TryGetValue(agentId, out var a) ? a : AgentWakeAvailability.Available);
    }

    private sealed class FakeProvisioner : IAgentScheduleProvisioner
    {
        public List<Guid> Provisioned { get; } = [];

        public ValueTask EnsureScheduleAsync(Guid agentId, CancellationToken ct)
        {
            Provisioned.Add(agentId);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeCapacity : IAgentCapacityStore
    {
        public List<(Guid Agent, DateTimeOffset Until, string Reason)> Blocks { get; } = [];

        public List<Guid> Cleared { get; } = [];

        public Action? OnBlock { get; set; }

        public ValueTask BlockAsync(Guid agentId, DateTimeOffset until, string reason, CancellationToken ct)
        {
            Blocks.Add((agentId, until, reason));
            OnBlock?.Invoke();
            return ValueTask.CompletedTask;
        }

        public ValueTask ClearAsync(Guid agentId, CancellationToken ct)
        {
            Cleared.Add(agentId);
            return ValueTask.CompletedTask;
        }
    }
}
