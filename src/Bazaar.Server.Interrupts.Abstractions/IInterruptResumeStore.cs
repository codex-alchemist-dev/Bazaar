namespace Bazaar.Server.Interrupts;

/// <summary>
/// A turn that an interrupt frame suspended (doc 24 section 3, doc 06 "Concurrency and recovery"). <paramref name="RequestJson"/> is the
/// run request needed to re-enter the turn; its shape belongs to the runtime glue and the store keeps it opaque.
/// </summary>
public sealed record SuspendedTurn(Guid FrameId, Guid AgentId, Guid TurnId, string RequestJson);

/// <summary>
/// The durable link between an interrupt frame and the turn it suspended (<c>interrupt_frame.resume_turn_id</c>). A frame holds at
/// most one suspended turn. A turn is resumed once the frame is done or cancelled, and a crash between the pop and the resume leaves
/// the row, so <see cref="ListDueAsync"/> finds it again.
/// </summary>
public interface IInterruptResumeStore
{
    /// <summary>
    /// The agent's active top frame that no turn has claimed yet, or null. A frame is claimed once a turn is recorded against it, and an
    /// agent with no frame, or only a suspended one, has none.
    /// </summary>
    Task<InterruptFrame?> FindUnclaimedActiveAsync(Guid agentId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records that <paramref name="turnId"/> is suspended for the frame. False when the frame is not active, belongs to another agent, or
    /// already holds a suspended turn; nothing changes then.
    /// </summary>
    Task<bool> RecordSuspendedAsync(Guid frameId, Guid agentId, Guid turnId, string requestJson, CancellationToken cancellationToken = default);

    /// <summary>Turns whose frame is done or cancelled and that have not been resumed, oldest first. Optionally for one agent.</summary>
    Task<IReadOnlyList<SuspendedTurn>> ListDueAsync(Guid? agentId = null, CancellationToken cancellationToken = default);

    /// <summary>Marks the frame's suspended turn as resumed (or as nothing left to resume). Idempotent; false when it was already marked.</summary>
    Task<bool> MarkResumedAsync(Guid frameId, CancellationToken cancellationToken = default);
}
