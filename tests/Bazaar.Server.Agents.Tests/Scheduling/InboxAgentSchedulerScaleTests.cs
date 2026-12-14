using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.Agents.Scheduling;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Start;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Tests.Agents.Scheduling;

/// <summary>
/// The wake pass at 10x agents (doc 06 "Wake model", weekly audit Y6): 200 agents due at once with a tenth of the turns hanging. Every healthy agent is woken
/// within a bounded number of passes, the hanging turns never hide the agents behind them, and the due-backlog gauge drains to zero.
/// </summary>
public sealed class InboxAgentSchedulerScaleTests
{
    private sealed class DrainingDueReader(IEnumerable<Guid> agents) : IDueAgentReader
    {
        private readonly List<Guid> _due = [.. agents];
        private readonly Lock _gate = new();

        public void Done(Guid agent)
        {
            lock (_gate)
                _due.Remove(agent);
        }

        public Task<IReadOnlyList<DueAgent>> PeekDueAgentsAsync(int limit, CancellationToken ct)
        {
            lock (_gate)
                return Task.FromResult<IReadOnlyList<DueAgent>>([.. _due.Take(limit).Select(id => new DueAgent(id, 1, DateTimeOffset.UnixEpoch))]);
        }
    }

    [Fact]
    public async Task Two_hundred_agents_with_a_tenth_of_the_turns_hanging_are_all_woken_and_the_backlog_drains()
    {
        var ct = TestContext.Current.CancellationToken;
        var agents = Enumerable.Range(0, 200).Select(_ => Guid.CreateVersion7()).ToArray();
        var hanging = agents.Take(20).ToHashSet();
        var reader = new DrainingDueReader(agents);
        var runner = new FakeTurnRunner();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.OnRun = async (request, token) =>
        {
            if (hanging.Contains(request.AgentId))
                await release.Task.WaitAsync(token);
            reader.Done(request.AgentId);
            return TurnEndReason.FinalMessage;
        };
        var options = new AgentSchedulerOptions { Enabled = true, MaxConcurrentTurns = 32, MaxAgentsPerPass = 20, FailedTurnBackoffJitter = 0 };
        var scheduler = new InboxAgentScheduler(
            reader,
            new TurnStarter(new FakeDueInboxReader(), new NoWakeChainDepthSource(), runner, new TurnStarterOptions()),
            new FakeLoopGuard(),
            new FixedGrants(["tool.a"]),
            options,
            new FakeTimeProvider(),
            NullLogger<InboxAgentScheduler>.Instance);

        // The hanging turns hold 20 of the 32 turn slots (an operator raises MaxConcurrentTurns with the company size); the passes that follow keep waking the rest. 180 healthy agents at 20 a pass need about 9 passes.
        var passes = new List<Task<AgentSchedulerPass>>();
        for (var i = 0; i < 40; i++)
        {
            passes.Add(scheduler.RunOnceAsync(ct));
            await Task.Delay(5, ct);
        }

        var healthyWoken = runner.Requests.Select(r => r.AgentId).Where(id => !hanging.Contains(id)).Distinct().Count();
        var last = await Task.WhenAny(passes.Skip(35)).WaitAsync(TimeSpan.FromSeconds(10), ct);
        Assert.Equal(180, healthyWoken);
        Assert.Equal(0, (await last).DueBacklog);
        Assert.All(hanging, id => Assert.Equal(1, runner.Requests.Count(r => r.AgentId == id)));

        release.SetResult();
        await Task.WhenAll(passes);
    }
}
