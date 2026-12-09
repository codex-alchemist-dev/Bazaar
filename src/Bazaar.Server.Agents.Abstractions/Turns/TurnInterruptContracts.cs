namespace Bazaar.Server.Agents.Turns;

/// <summary>An interrupt frame that wants the agent, found at a tool boundary (doc 24 section 3).</summary>
/// <param name="FrameId">The interrupt frame that now owns the agent.</param>
public sealed record TurnInterruptSignal(Guid FrameId);

/// <summary>
/// The turn loop's view of the interrupt stack (doc 24 section 3, doc 06 "Concurrency and recovery"). The runner calls it at tool
/// boundaries of a top-level turn only; the interrupt module implements it. The runner knows nothing of frames beyond the id.
/// </summary>
public interface ITurnInterruptGate
{
    /// <summary>
    /// The pending frame for this turn's agent, or null. A frame this turn already serves, and a frame another suspended turn has claimed,
    /// are not pending.
    /// </summary>
    ValueTask<TurnInterruptSignal?> PollAsync(TurnRunRequest request, Guid turnId, CancellationToken cancellationToken);

    /// <summary>
    /// Records, durably, that <paramref name="turnId"/> is suspended for the frame, with the request needed to re-enter it. Returns false
    /// when the frame is gone or already claimed; the turn then goes on.
    /// </summary>
    ValueTask<bool> SuspendAsync(TurnRunRequest request, Guid turnId, TurnInterruptSignal signal, CancellationToken cancellationToken);

    /// <summary>
    /// Called after a top-level turn has ended and its lease is released. When the turn served an interrupt frame and ended with a final
    /// message, the gate pops the frame and re-enters the turn that frame suspended.
    /// </summary>
    ValueTask EndedAsync(TurnRunRequest request, TurnRunOutcome outcome, CancellationToken cancellationToken);
}

/// <summary>Re-enters a turn that is still running, for example one suspended by an interrupt or left by a crash (doc 06 restart path).</summary>
public interface ITurnResumer
{
    /// <summary>Continues <paramref name="turnId"/>: completed steps are reused and the model is called only for the next one.</summary>
    Task<TurnRunOutcome> ResumeAsync(Guid turnId, TurnRunRequest request, CancellationToken cancellationToken);
}
