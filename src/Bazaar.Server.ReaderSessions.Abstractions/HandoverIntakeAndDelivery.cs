using System.Collections.Immutable;
using Bazaar.Server.Security.Readers;
using Bazaar.Server.Security.Taint;

namespace Bazaar.Server.ReaderSessions;

/// <summary>The outcome of submitting untrusted input through a reader session and storing the result.</summary>
public abstract record HandoverIntakeResult
{
    /// <summary>A row was stored. <see cref="Status"/> is accepted or quarantined; only accepted rows deliver.</summary>
    public sealed record Stored(Guid HandoverId, HandoverStatus Status, ImmutableArray<Guid> SourceRefs) : HandoverIntakeResult;

    /// <summary>No row: the request was refused, the model failed, or the request was not structured.</summary>
    public sealed record Failed(string Detail) : HandoverIntakeResult;
}

/// <summary>
/// The only write path from a reader session to a hand-over row. A route (mail triage, GitHub items) calls this with the untrusted text
/// and a schema id; it never calls the model gateway itself and never sees the text again.
/// </summary>
public interface IHandoverIntake
{
    /// <summary>Runs a structured reader session (the request must name a schema) and stores the outcome.</summary>
    Task<HandoverIntakeResult> SubmitAsync(ReaderSessionRequest request, CancellationToken ct);
}

/// <summary>Why a delivery was refused.</summary>
public enum HandoverDeliveryRefusal
{
    /// <summary>No row with that id.</summary>
    NotFound,

    /// <summary>The row is quarantined or released. Neither delivers.</summary>
    NotAccepted,

    /// <summary>The schema is no longer registered.</summary>
    SchemaUnavailable,

    /// <summary>The stored payload no longer passes its schema.</summary>
    PayloadInvalid,

    /// <summary>The actor agent id is blank.</summary>
    MissingAgent,

    /// <summary>The row was read for another agent. A hand-over delivers only to the agent whose reader session produced it.</summary>
    WrongRecipient,
}

/// <summary>The outcome of delivering a hand-over to an actor.</summary>
public abstract record ActorHandoverDeliveryResult
{
    /// <summary>
    /// The data block for the actor's context. <see cref="Taint"/> is clean: a hand-over carries no taint sources (doc 15 Q2 default),
    /// so the actor session is not escalated. Raw external text is not in <see cref="Text"/>.
    /// </summary>
    public sealed record Delivered(Guid HandoverId, string SchemaId, string Text, ImmutableArray<Guid> SourceRefs, SessionTaint Taint)
        : ActorHandoverDeliveryResult;

    /// <summary>Nothing was delivered.</summary>
    public sealed record Refused(Guid HandoverId, HandoverDeliveryRefusal Reason) : ActorHandoverDeliveryResult;
}

/// <summary>The only way a reader's output reaches an actor (doc 15, "Hand-over rows and delivery").</summary>
public interface IActorHandoverDelivery
{
    /// <summary>Loads an accepted row, re-validates it, and renders the data block. Writes an audit entry either way.</summary>
    Task<ActorHandoverDeliveryResult> DeliverAsync(Guid handoverId, string actorAgentId, CancellationToken ct);

    /// <summary>Delivers up to <paramref name="limit"/> accepted rows of the actor that were not delivered yet, oldest first, and marks them delivered.</summary>
    Task<IReadOnlyList<ActorHandoverDeliveryResult.Delivered>> DeliverPendingAsync(string actorAgentId, int limit, CancellationToken ct);
}
