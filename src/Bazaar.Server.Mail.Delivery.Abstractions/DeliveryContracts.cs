namespace Bazaar.Server.Mail.Delivery;

// Ports of the built-in mail server's inbound delivery and outbound submission (docs/design/22-email-subsystem.md, "Inbound delivery,
// submission and mail sealing", PROPOSED). The module that implements the receiver's sink takes everything it needs from these seams,
// so the stores, the GC and the reader session are replaceable and every one of them may be absent.

/// <summary>A Bazaar-managed mailbox as the delivery store sees it: the <c>mail_mailbox</c> id and the bound Soul (null for an owner address).</summary>
public sealed record DeliveryMailbox(Guid Id, Guid? SoulId, MailboxRef Address);

/// <summary>Where a stored inbound message stands. Only <see cref="Received"/> and <see cref="Delivered"/> are visible to IMAP.</summary>
public enum StoredMailState
{
    /// <summary>Stored but not yet looked at by the reader, or the reader failed or refused. Never visible to IMAP or to an agent.</summary>
    Held,

    /// <summary>Stored with no reader route configured (store only). Visible to IMAP.</summary>
    Received,

    /// <summary>The reader hand-over was accepted. Visible to IMAP, and the inbox GC has been told.</summary>
    Delivered,
}

/// <summary>One inbound message to store. The bytes are sealed by the store; they are never logged or put in a GC message.</summary>
/// <param name="Mailbox">The <c>mail_mailbox</c> id the message is for.</param>
/// <param name="RfcMessageId">The dedupe key within the mailbox: the Message-ID, or a digest of the bytes when the message has none.</param>
/// <param name="FromAddress">The sender as written, or null.</param>
/// <param name="ScreenCodes">The screen codes: the authentication results as words (<c>spf=pass</c>), never content.</param>
/// <param name="AuthenticationJson">The authentication results as JSON text; sealed by the store.</param>
/// <param name="Raw">The raw message exactly as received.</param>
/// <param name="ReceivedAt">When the receiver accepted it.</param>
/// <param name="State">The state to store it in.</param>
public sealed record InboundMailToStore(
    Guid Mailbox,
    string RfcMessageId,
    string? FromAddress,
    IReadOnlyList<string> ScreenCodes,
    string AuthenticationJson,
    ReadOnlyMemory<byte> Raw,
    DateTimeOffset ReceivedAt,
    StoredMailState State);

/// <summary>The result of storing one message. <see cref="Duplicate"/> is true when the mailbox already had this Message-ID: nothing was stored again.</summary>
public sealed record StoredMail(Guid MessageId, bool Duplicate);

/// <summary>
/// The delivery module's store (the Postgres provider implements it over <c>mail_message</c>). A body is sealed through the column sealer
/// with the same context the IMAP read store opens it with. Any failure to store throws, so the receiver answers "try later".
/// </summary>
public interface IMailDeliveryStore
{
    /// <summary>The mailbox for an address, or null when there is none.</summary>
    Task<DeliveryMailbox?> FindMailboxAsync(MailboxRef address, CancellationToken ct);

    /// <summary>Stores one inbound message sealed, once per mailbox and Message-ID (a repeat returns the stored one with Duplicate set).</summary>
    Task<StoredMail> StoreInboundAsync(InboundMailToStore mail, CancellationToken ct);

    /// <summary>Moves a stored message to a new state and records the GC event that announced it, when there is one.</summary>
    Task SetStateAsync(Guid messageId, StoredMailState state, Guid? gcMessageId, CancellationToken ct);

    /// <summary>Held inbound messages the sweeper may retry now, oldest first, at most <see cref="HeldMailQuery.Limit"/> (doc 22, held-mail sweeper).</summary>
    Task<IReadOnlyList<HeldMail>> ListHeldAsync(HeldMailQuery query, CancellationToken ct);

    /// <summary>The raw message of a stored message, opened from its sealed body, or null when it is gone or cannot be opened.</summary>
    Task<byte[]?> ReadRawAsync(Guid messageId, CancellationToken ct);

    /// <summary>Counts one reader attempt on a held message and stamps its time. Returns the new attempt count (0 when the row is not held).</summary>
    Task<int> RecordAttemptAsync(Guid messageId, DateTimeOffset at, CancellationToken ct);

    /// <summary>What is held: all of it, how much has used up <paramref name="maxAttempts"/>, and the oldest.</summary>
    Task<HeldMailStats> HeldStatsAsync(int maxAttempts, CancellationToken ct);
}

/// <summary>One held inbound message as the sweeper sees it. No body: <see cref="IMailDeliveryStore.ReadRawAsync"/> opens that.</summary>
/// <param name="MessageId">The <c>mail_message</c> id.</param>
/// <param name="Mailbox">The mailbox it was delivered to.</param>
/// <param name="ReceivedAt">When the receiver accepted it.</param>
/// <param name="ScreenCodes">The screen codes stored with it.</param>
/// <param name="Attempts">Reader attempts so far.</param>
public sealed record HeldMail(Guid MessageId, DeliveryMailbox Mailbox, DateTimeOffset ReceivedAt, IReadOnlyList<string> ScreenCodes, int Attempts);

/// <summary>Which held messages are due. A row is due when it is older than <see cref="OlderThan"/>, under <see cref="MaxAttempts"/>, and past its backoff at <see cref="Now"/>.</summary>
/// <param name="Now">The time the pass runs at.</param>
/// <param name="OlderThan">Only rows received at or before this are due.</param>
/// <param name="MaxAttempts">Rows with this many attempts or more are exhausted and never listed.</param>
/// <param name="BackoffBase">The wait after the first attempt; it doubles with every attempt.</param>
/// <param name="BackoffMax">The longest wait.</param>
/// <param name="Limit">The most rows to return.</param>
public sealed record HeldMailQuery(DateTimeOffset Now, DateTimeOffset OlderThan, int MaxAttempts, TimeSpan BackoffBase, TimeSpan BackoffMax, int Limit);

/// <summary>Held mail at one moment, for health.</summary>
/// <param name="Total">All held inbound messages.</param>
/// <param name="Exhausted">Held messages with no attempts left.</param>
/// <param name="OldestReceivedAt">When the oldest held message was received, or null when none is held.</param>
public sealed record HeldMailStats(int Total, int Exhausted, DateTimeOffset? OldestReceivedAt);

/// <summary>The agent and inbox GC one mailbox's mail goes to.</summary>
public sealed record MailInboxRoute(Guid AgentId, Guid InboxGcId);

/// <summary>
/// Finds where a mailbox's mail goes (the agent bound to the mailbox and its inbox GC). Null means "no route": the delivery module then
/// only stores the message (no reader session, no GC message). No implementation registered means the same.
/// </summary>
public interface IMailInboxRouter
{
    /// <summary>The route for a mailbox, or null when there is none.</summary>
    Task<MailInboxRoute?> ResolveAsync(DeliveryMailbox mailbox, CancellationToken ct);
}

/// <summary>
/// Which agent a Soul-bound mailbox belongs to. <c>mail_mailbox</c> holds only the Soul id and no document says how it becomes an agent
/// id for mail, so the mapping is a port with no shipped implementation (doc 22, "Open"): until one is composed the delivery module only stores.
/// </summary>
public interface IMailboxAgentDirectory
{
    /// <summary>The agent id for a Soul id, or null when none is bound.</summary>
    Task<Guid?> AgentForSoulAsync(Guid soulId, CancellationToken ct);
}

/// <summary>What the inbox GC is told about one delivered message. No body, no subject, no link (doc 22 inbound step 6).</summary>
/// <param name="Route">The agent and inbox GC.</param>
/// <param name="MailMessageId">The <c>mail_message</c> id.</param>
/// <param name="SenderDomain">The sender's domain, or null when it cannot be read.</param>
/// <param name="ReceivedAt">When the mail was accepted.</param>
/// <param name="ScreenCodes">The screen codes.</param>
public sealed record InboxMailNotice(MailInboxRoute Route, Guid MailMessageId, string? SenderDomain, DateTimeOffset ReceivedAt, IReadOnlyList<string> ScreenCodes);

/// <summary>Posts the system <c>external_mail</c> message to an agent's inbox GC. Idempotent on the mail message id. Returns the GC event id.</summary>
public interface IInboxMailPoster
{
    /// <summary>Posts the notice. Throws when the GC cannot take it.</summary>
    Task<Guid> PostAsync(InboxMailNotice notice, CancellationToken ct);
}

/// <summary>The tier gate's answer for one outbound message (doc 15, doc 22 outbound step 1).</summary>
public enum OutboundGateOutcome
{
    /// <summary>The message may go on to the send.</summary>
    Allow,

    /// <summary>The owner has to approve this message first. Nothing is sent now.</summary>
    NeedsApproval,

    /// <summary>The message is refused for good.</summary>
    Refuse,
}

/// <summary>The tier check for one outbound message.</summary>
public interface IOutboundTierGate
{
    /// <summary>Decides on one message. The shipped gate answers <see cref="OutboundGateOutcome.NeedsApproval"/> for everything.</summary>
    Task<OutboundGateOutcome> CheckAsync(OutboundMail mail, CancellationToken ct);
}

/// <summary>Names the back end that sends for a mailbox. Null means there is none, and the submission is answered "try later".</summary>
public interface IOutboundBackendResolver
{
    /// <summary>The back end for the sender, or null.</summary>
    IMailBackend? Resolve(MailboxRef from);
}
