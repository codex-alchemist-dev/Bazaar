namespace Bazaar.Server.Mail.Delivery;

// The owner re-queue port (docs/design/22-email-subsystem.md, "Owner re-queue routes for exhausted held mail and failed outbound mail",
// PROPOSED). A separate port, so the delivery and outbound stores keep their shape. It carries metadata only: no body, no subject, no recipient.

/// <summary>What a re-queue did.</summary>
public enum RequeueOutcome
{
    /// <summary>The row was put back for another try.</summary>
    Requeued,

    /// <summary>No such row.</summary>
    NotFound,

    /// <summary>The row exists but is not exhausted (held) or not failed (outbound); nothing changed.</summary>
    NotEligible,
}

/// <summary>A held inbound message that used all its sweeper attempts. No content.</summary>
/// <param name="MessageId">The <c>mail_message</c> id.</param>
/// <param name="Mailbox">The mailbox it was delivered to.</param>
/// <param name="ReceivedAt">When the receiver accepted it.</param>
/// <param name="Attempts">Reader attempts so far.</param>
/// <param name="LastAttemptAt">When the last attempt ran, or null.</param>
public sealed record ExhaustedHeldMail(Guid MessageId, MailboxRef Mailbox, DateTimeOffset ReceivedAt, int Attempts, DateTimeOffset? LastAttemptAt);

/// <summary>A failed outbound message. No body and no recipient; <see cref="LastError"/> is the fixed reason code.</summary>
/// <param name="MessageId">The <c>mail_message</c> id.</param>
/// <param name="Mailbox">The sending mailbox.</param>
/// <param name="CreatedAt">When it was queued.</param>
/// <param name="Attempts">Send attempts so far.</param>
/// <param name="LastError">The reason code of the last failure, or null.</param>
/// <param name="NextAttemptAt">The next attempt time, or null (a failed row has none).</param>
public sealed record FailedOutboundMail(Guid MessageId, MailboxRef Mailbox, DateTimeOffset CreatedAt, int Attempts, string? LastError, DateTimeOffset? NextAttemptAt);

/// <summary>Lists and re-queues what gave up. Every call may throw when the store is unavailable.</summary>
public interface IMailRequeueStore
{
    /// <summary>Held inbound messages with <paramref name="maxAttempts"/> attempts or more, oldest first, at most <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<ExhaustedHeldMail>> ListExhaustedHeldAsync(int maxAttempts, int limit, CancellationToken ct);

    /// <summary>Resets a held, exhausted row's attempts and last-attempt time so the sweeper takes it on its next pass. Changes nothing else.</summary>
    Task<RequeueOutcome> RequeueHeldAsync(Guid messageId, int maxAttempts, CancellationToken ct);

    /// <summary>Failed outbound messages, oldest first, at most <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<FailedOutboundMail>> ListFailedOutboundAsync(int limit, CancellationToken ct);

    /// <summary>Puts a failed outbound row back to pending (attempts 0, due at <paramref name="now"/>), same idempotency key, so it is sent once.</summary>
    Task<RequeueOutcome> RequeueOutboundAsync(Guid messageId, DateTimeOffset now, CancellationToken ct);
}
