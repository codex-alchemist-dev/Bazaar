using Bazaar.Server.Agents.LoopGuard;
using Bazaar.Server.Gc.Mentions;
using Cdax.Testing;

namespace Bazaar.Server.Tests.Agents.LoopGuard;

/// <summary>A person's message in a GC clears that GC's loop-guard counts, so agents are not locked out of a thread a person is still using.</summary>
public sealed class LoopGuardHumanMessageObserverTests
{
    private static readonly Guid _gc = Guid.Parse("0196a6f0-0000-7000-8000-000000000301");
    private static readonly Guid _otherGc = Guid.Parse("0196a6f0-0000-7000-8000-000000000302");

    [Fact]
    public void A_human_message_resets_the_agent_message_count_of_that_gc_only()
    {
        var guard = new LoopGuardFacade(new FakeClock(), new LoopGuardOptions { ThreadAgentMessages = 2, PingPongLimit = 100 });
        IGcHumanMessageObserver observer = new LoopGuardHumanMessageObserver(guard);
        Assert.False(guard.Check(new AgentMessage(_gc, "agent-a", 0)).Tripped);
        Assert.False(guard.Check(new AgentMessage(_gc, "agent-a", 0)).Tripped);
        Assert.False(guard.Check(new AgentMessage(_otherGc, "agent-a", 0)).Tripped);

        // Without the reset the third agent message in the thread trips.
        observer.OnHumanMessage(_gc);

        Assert.False(guard.Check(new AgentMessage(_gc, "agent-a", 0)).Tripped);
        Assert.False(guard.Check(new AgentMessage(_gc, "agent-a", 0)).Tripped);
        Assert.True(guard.Check(new AgentMessage(_gc, "agent-a", 0)).Tripped);
        Assert.False(guard.Check(new AgentMessage(_otherGc, "agent-a", 0)).Tripped);
    }
}
