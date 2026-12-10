using Bazaar.Server.Gc.Mentions;

namespace Bazaar.Server.Agents.LoopGuard;

/// <summary>
/// Feeds a person's GC message to the loop guard as a <see cref="HumanMessage"/>, which clears that thread's counters (agent messages since a
/// human, ping-pong run). Without it the "agent messages in this thread" count only goes up, and after the limit every post of every agent in the
/// GC is refused until the process restarts.
/// </summary>
public sealed class LoopGuardHumanMessageObserver(ILoopGuard guard) : IGcHumanMessageObserver
{
    /// <inheritdoc />
    public void OnHumanMessage(Guid gcId) => guard.Check(new HumanMessage(gcId));
}
