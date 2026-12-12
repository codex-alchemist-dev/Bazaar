namespace Bazaar.Server.WorkLife.Postgres.Tests;

public sealed class OverrideAwareAvailabilityReaderTests
{
    private static readonly Guid _called = Guid.NewGuid();

    private sealed class Overrides : IAvailabilityOverrides
    {
        public bool IsCalledIn(Guid agentId) => agentId == _called;
    }

    private sealed class Stub(AgentWakeAvailability answer) : IAgentAvailabilityReader
    {
        public ValueTask<AgentWakeAvailability> GetAsync(Guid agentId, CancellationToken ct) => ValueTask.FromResult(answer);
    }

    [Theory]
    [InlineData("off shift", true)]
    [InlineData("on break", true)]
    [InlineData("on vacation", false)]
    [InlineData("capacity blocked", false)]
    public async Task A_called_in_agent_is_lifted_from_a_plain_rest_but_never_from_vacation_or_a_capacity_block(string reason, bool lifted)
    {
        var reader = new OverrideAwareAvailabilityReader(new Stub(AgentWakeAvailability.Resting(reason)), new Overrides());

        Assert.Equal(lifted, (await reader.GetAsync(_called, TestContext.Current.CancellationToken)).CanWake);
        Assert.False((await reader.GetOwnAsync(_called, TestContext.Current.CancellationToken)).CanWake);
    }

    [Fact]
    public async Task An_agent_that_is_not_called_in_keeps_its_own_availability()
    {
        var reader = new OverrideAwareAvailabilityReader(new Stub(AgentWakeAvailability.Resting("off shift")), new Overrides());

        Assert.False((await reader.GetAsync(Guid.NewGuid(), TestContext.Current.CancellationToken)).CanWake);
    }

    private sealed class Drain(Guid allowed) : IDrainWakeAllowance
    {
        public bool AllowsDrainWake(Guid agentId) => agentId == allowed;
    }

    [Fact]
    public async Task A_draining_agent_is_woken_only_while_the_drain_allowance_says_so()
    {
        var allowed = Guid.NewGuid();
        var reader = new OverrideAwareAvailabilityReader(new Stub(AgentWakeAvailability.FinishingWork()), null, new Drain(allowed));

        Assert.True((await reader.GetAsync(allowed, TestContext.Current.CancellationToken)).CanWake);
        Assert.False((await reader.GetAsync(Guid.NewGuid(), TestContext.Current.CancellationToken)).CanWake);
        Assert.True((await reader.GetOwnAsync(allowed, TestContext.Current.CancellationToken)).Draining);
    }

    [Fact]
    public async Task The_drain_allowance_lifts_nothing_but_a_drain()
    {
        var allowed = Guid.NewGuid();
        var reader = new OverrideAwareAvailabilityReader(new Stub(AgentWakeAvailability.Resting("on vacation")), null, new Drain(allowed));

        Assert.False((await reader.GetAsync(allowed, TestContext.Current.CancellationToken)).CanWake);
    }

    [Fact]
    public async Task A_draining_agent_stays_blocked_for_a_call_in_alone()
    {
        var reader = new OverrideAwareAvailabilityReader(new Stub(AgentWakeAvailability.FinishingWork()), new Overrides(), new Drain(Guid.NewGuid()));

        Assert.False((await reader.GetAsync(_called, TestContext.Current.CancellationToken)).CanWake);
    }
}
