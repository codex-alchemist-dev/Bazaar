namespace Bazaar.Server.HandoverInbox;

/// <summary>
/// Tells an actor agent that an accepted reader hand-over is waiting (doc 15 "Hand-over rows and delivery", doc 06 wake model).
/// A feature route that has stored an accepted hand-over for an actor calls this once; the actor wakes with a <c>handover</c>
/// inbox item and its context carries the data block that <c>IActorHandoverDelivery</c> renders. The row holds the hand-over id
/// only, never the payload.
/// </summary>
public interface IHandoverInbox
{
    /// <summary>
    /// Writes the inbox item. Returns false when the same hand-over was already queued for the agent (the call is idempotent).
    /// </summary>
    Task<bool> NotifyAcceptedAsync(Guid handoverId, Guid actorAgentId, CancellationToken cancellationToken = default);
}
