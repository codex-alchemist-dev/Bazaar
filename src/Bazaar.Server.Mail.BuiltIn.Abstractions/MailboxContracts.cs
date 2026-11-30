namespace Bazaar.Server.Mail.BuiltIn;

/// <summary>
/// One Bazaar-managed mailbox on a domain whose back end is <c>builtin_server</c> (doc 22, "Built-in SMTP/IMAP server module").
/// <see cref="Id"/> is the <c>mail_mailbox</c> id. It is the stable key the later IMAP read side hangs its per-mailbox state on
/// (UIDVALIDITY, UIDs and flags), so IMAP can be added as a separate store without changing this record.
/// </summary>
public sealed record BuiltInMailbox(Guid Id, MailboxRef Address);

/// <summary>
/// The mailbox lookups the SMTP listeners need. The Postgres provider implements it over <c>mail_domain</c> and <c>mail_mailbox</c>.
/// Every method matches the domain and the local part case-insensitively and answers null or false for anything it cannot prove,
/// so a store failure never widens what the listeners accept.
/// </summary>
/// <remarks>
/// IMAP (a later work package) adds a read-side store keyed by <see cref="BuiltInMailbox.Id"/> next to this one. It is a separate
/// interface on purpose: the receive and submission listeners must not gain the ability to read or change stored mail.
/// </remarks>
public interface IMailboxStore
{
    /// <summary>
    /// The mailbox for an address when its domain is active with back end <c>builtin_server</c> and the mailbox itself is active; else null.
    /// Port 25 accepts a recipient only when this returns a mailbox, which is what keeps the server from being an open relay.
    /// </summary>
    Task<BuiltInMailbox?> FindDeliverableAsync(string domain, string localPart, CancellationToken ct);

    /// <summary>
    /// True when the address is any configured Bazaar mailbox, whatever its domain's back end or state. Submission refuses such a
    /// recipient: mail between two Bazaar addresses stays in GCs (doc 22 outbound step 5).
    /// </summary>
    Task<bool> IsBazaarAddressAsync(string domain, string localPart, CancellationToken ct);
}
