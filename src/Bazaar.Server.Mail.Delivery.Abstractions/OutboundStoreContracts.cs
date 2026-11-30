namespace Bazaar.Server.Mail.Delivery;

// Port of the durable outbound store (docs/design/22-email-subsystem.md, "Durable outbound store and the Sent copy", PROPOSED). The submission
// sink persists a message before it sends; a worker retries what is due. Every part is replaceable and the store may be absent: without one the
// submission sink keeps its in-memory behaviour.

/// <summary>Where a durable outbound row stands (<c>mail_outbound.status</c>).</summary>
public enum OutboundStatus
{
    /// <summary>Queued: due now, or at its next attempt time.</summary>
    Pending,

    /// <summary>Claimed by a sender; the lease says how long it may stay claimed.</summary>
    Sending,

    /// <summary>Handed to the back end; the Sent copy is visible.</summary>
    Sent,

    /// <summary>Given up (attempts used, or refused later). Never dropped silently: it stays and the module health reports it.</summary>
    Failed,
}

/// <summary>One submission to persist. <see cref="SentCopy"/> is the composed message; the store seals it.</summary>
/// <param name="Mail">The message; its key is the idempotency key.</param>
/// <param name="RfcMessageId">The Message-ID of the Sent copy, derived from the key.</param>
/// <param name="SentCopy">The composed RFC 5322 message that the Sent folder shows.</param>
/// <param name="Now">The persist time.</param>
public sealed record OutboundToStore(OutboundMail Mail, string RfcMessageId, ReadOnlyMemory<byte> SentCopy, DateTimeOffset Now);

/// <summary>The result of persisting one submission. <see cref="Duplicate"/> is true when the key was already stored: nothing was written again.</summary>
public sealed record QueuedOutbound(Guid MessageId, OutboundStatus Status, bool Duplicate);

/// <summary>A claimed send: the rebuilt message and the attempt number this claim used.</summary>
public sealed record OutboundJob(OutboundMail Mail, Guid MessageId, int Attempt);

/// <summary>Counts for health and logging. No content.</summary>
public sealed record OutboundBacklog(int Pending, int Sending, int Failed);

/// <summary>The durable outbound store (the Postgres provider implements it over <c>mail_message</c> and <c>mail_outbound</c>). A failure throws.</summary>
public interface IOutboundMailStore
{
    /// <summary>Persists one submission once per key, or returns the stored one with Duplicate set. Null when the sender has no mailbox.</summary>
    Task<QueuedOutbound?> EnqueueAsync(OutboundToStore mail, CancellationToken ct);

    /// <summary>
    /// Claims one row to send: a due <c>pending</c> row, or a <c>sending</c> row whose lease ran out, with attempts left. Null when the key is
    /// not claimable (not due, already sent, in flight under a live lease, or out of attempts).
    /// </summary>
    Task<OutboundJob?> ClaimAsync(string key, DateTimeOffset now, TimeSpan lease, int maxAttempts, CancellationToken ct);

    /// <summary>The keys that are due, oldest first, at most <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<string>> DueKeysAsync(DateTimeOffset now, int limit, CancellationToken ct);

    /// <summary>Records the back end's receipt, sets the row and the message to sent and writes the Sent copy. Idempotent: a repeat changes nothing.</summary>
    Task MarkSentAsync(string key, string backendMessageId, DateTimeOffset now, CancellationToken ct);

    /// <summary>Puts a claimed row back to pending for <paramref name="nextAttemptAt"/>. <paramref name="refundAttempt"/> gives the attempt back.</summary>
    Task MarkRetryAsync(string key, DateTimeOffset nextAttemptAt, string reasonCode, bool refundAttempt, CancellationToken ct);

    /// <summary>Gives a row up for good: the row and the message become failed.</summary>
    Task MarkFailedAsync(string key, string reasonCode, CancellationToken ct);

    /// <summary>Fails the rows that have used all their attempts and are not in flight. Returns how many.</summary>
    Task<int> FailExhaustedAsync(int maxAttempts, DateTimeOffset now, CancellationToken ct);

    /// <summary>Row counts by status.</summary>
    Task<OutboundBacklog> CountAsync(CancellationToken ct);
}
