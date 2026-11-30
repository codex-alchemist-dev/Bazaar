namespace Bazaar.Server.Mail.BuiltIn;

/// <summary>
/// The fixed folders of a Bazaar-managed mailbox (doc 22, WP9 IMAP read side). There are no user folders: the set is closed, so a
/// client can neither create a folder nor reach mail through a folder name it invented.
/// </summary>
public enum MailFolder
{
    /// <summary>Mail received for the mailbox (inbound, accepted or released).</summary>
    Inbox,

    /// <summary>Mail the mailbox sent (outbound, state sent).</summary>
    Sent,
}

/// <summary>The IMAP system flags a message can carry. Keywords are not supported.</summary>
[Flags]
public enum MailMarks
{
    /// <summary>No flag.</summary>
    None = 0,

    /// <summary><c>\Seen</c>.</summary>
    Seen = 1,

    /// <summary><c>\Answered</c>.</summary>
    Answered = 2,

    /// <summary><c>\Flagged</c>.</summary>
    Flagged = 4,

    /// <summary><c>\Deleted</c>: removed by the next expunge.</summary>
    Deleted = 8,

    /// <summary><c>\Draft</c>.</summary>
    Draft = 16,

    /// <summary>Every supported flag.</summary>
    All = Seen | Answered | Flagged | Deleted | Draft,
}

/// <summary>A folder's counters. <see cref="UidValidity"/> and <see cref="UidNext"/> fit in 32 bits, as IMAP requires.</summary>
public sealed record MailFolderStatus(long UidValidity, long UidNext, int Messages, int Unseen);

/// <summary>One visible message as the IMAP layer lists it.</summary>
/// <param name="Uid">The IMAP UID. It rises with arrival order and is never reused in a mailbox.</param>
/// <param name="Flags">The stored flags.</param>
/// <param name="Size">The raw message size in bytes.</param>
/// <param name="InternalDate">When the server received the message.</param>
/// <param name="From">The envelope sender address, or null when unknown. Used by SEARCH FROM only.</param>
public sealed record MailMessageSummary(long Uid, MailMarks Flags, long Size, DateTimeOffset InternalDate, string? From);

/// <summary>
/// The read side the IMAP listener needs (doc 22, "Built-in SMTP/IMAP server module"). It is a separate interface from
/// <see cref="IMailboxStore"/> on purpose: the SMTP listeners hold only the lookup interface and so cannot read or change stored mail.
/// Every method is keyed by a mailbox id, and every implementation must answer only for that mailbox, so a session that holds one
/// mailbox id cannot reach another mailbox's mail. Quarantined mail (state held, reported or purged, or a held quarantine entry) is
/// never listed, counted, read, flagged or expunged: each method answers as if it did not exist.
/// </summary>
public interface IMailboxReadStore
{
    /// <summary>The counters of a folder. The UIDVALIDITY of a mailbox is stable for its life; UIDNEXT only rises.</summary>
    Task<MailFolderStatus> GetStatusAsync(Guid mailboxId, MailFolder folder, CancellationToken ct);

    /// <summary>
    /// The visible messages of a folder in ascending UID order. At most <paramref name="max"/> are returned: when there are more,
    /// the newest ones (the highest UIDs).
    /// </summary>
    Task<IReadOnlyList<MailMessageSummary>> ListAsync(Guid mailboxId, MailFolder folder, int max, CancellationToken ct);

    /// <summary>The raw message bytes, or null when the UID is not visible or the body cannot be opened.</summary>
    Task<byte[]?> ReadAsync(Guid mailboxId, MailFolder folder, long uid, CancellationToken ct);

    /// <summary>
    /// Adds and removes flags on one message and returns the flags it has now, or null when the UID is not visible. Setting the same
    /// flags twice changes nothing.
    /// </summary>
    Task<MailMarks?> UpdateFlagsAsync(Guid mailboxId, MailFolder folder, long uid, MailMarks add, MailMarks remove, CancellationToken ct);

    /// <summary>
    /// Removes every message flagged <c>\Deleted</c> from the folder's view and returns their UIDs in ascending order. The stored
    /// message is kept (GC history is never purged); it just stops being listed. UIDs are not reused.
    /// </summary>
    Task<IReadOnlyList<long>> ExpungeAsync(Guid mailboxId, MailFolder folder, CancellationToken ct);
}
