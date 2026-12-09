using Bazaar.Server.Security.KillSwitch;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Security.Tests.KillSwitch;

/// <summary>An engage that races a resume must leave the agent stopped once the engage has returned, in the cache and in the store.</summary>
public sealed class KillSwitchResumeRaceTests
{
    private static readonly DateTimeOffset _start = new(2026, 11, 19, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_breach_that_lands_while_a_resume_is_releasing_keeps_the_agent_stopped()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new InMemoryKillSwitchStateStore();
        var containment = new GatedContainment();
        var engine = new KillSwitchEngine(new InMemoryKillSwitchAuditSink(), containment, store, new FakeTimeProvider(_start));
        await engine.WaitUntilStateLoadedAsync(ct);
        await engine.EngageAgentAsync("owner-1", "agent-a", "First breach", ct);

        var resume = engine.ResumeAgentAsync("agent-a", "Back to work", ReleaseRequests.Unsigned("agent-a", "owner-1"), ct);
        await containment.ReleaseEntered.Task.WaitAsync(ct);

        await engine.EngageAgentAsync(KillSwitchEngine.BreachActorId, "agent-a", "Second breach", ct);
        containment.AllowRelease.SetResult();
        await resume;

        // The second stop was engaged after the release began, so the resume must not lift it.
        Assert.False(engine.Evaluate("agent-a", ToolEffect.Write).Allowed);
        var stored = await store.LoadAsync(ct);
        Assert.Contains(stored.AgentStops, stop => stop.AgentId == "agent-a" && stop.Reason == "Second breach");
    }

    /// <summary>A containment whose release blocks until the test lets it finish.</summary>
    private sealed class GatedContainment : IAgentContainment
    {
        public TaskCompletionSource ReleaseEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource AllowRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task ContainAsync(string agentId, string actorId, CancellationToken ct = default) => Task.CompletedTask;

        public Task<ReleaseChallenge?> IssueReleaseChallengeAsync(string agentId, string deviceId, CancellationToken ct = default) =>
            Task.FromResult<ReleaseChallenge?>(null);

        public async Task<ContainmentReleaseResult> ReleaseAsync(string agentId, ContainmentReleaseRequest request, CancellationToken ct = default)
        {
            ReleaseEntered.TrySetResult();
            await AllowRelease.Task.WaitAsync(ct);
            return new ContainmentReleaseResult(ContainmentReleaseOutcome.Released);
        }
    }
}
