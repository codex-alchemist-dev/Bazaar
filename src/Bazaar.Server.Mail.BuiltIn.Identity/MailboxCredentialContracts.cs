namespace Bazaar.Server.Mail.BuiltIn.Identity;

/// <summary>
/// One stored app credential of a mailbox. Only a keyed hash of the secret is held (never the secret), and the record never prints it.
/// </summary>
/// <param name="Id">The credential id (the id of the issue result, and the id revoke takes).</param>
/// <param name="Mailbox">The mailbox it logs in to, lower case.</param>
/// <param name="Label">A short operator-chosen name ("laptop", "phone"). Not secret.</param>
/// <param name="Hash">HMAC-SHA256 of the secret under the installation's credential key, bound to the mailbox. 32 bytes.</param>
/// <param name="CreatedAt">When it was issued.</param>
/// <param name="ExpiresAt">When it stops working, or null for no expiry.</param>
/// <param name="RevokedAt">When it was revoked, or null while it is live.</param>
public sealed record MailboxCredentialRecord(
    Guid Id,
    MailboxRef Mailbox,
    string Label,
    byte[] Hash,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? RevokedAt)
{
    /// <summary>True when the credential is neither revoked nor expired at <paramref name="now"/>.</summary>
    public bool IsActive(DateTimeOffset now) => RevokedAt is null && (ExpiresAt is null || ExpiresAt > now);

    /// <inheritdoc />
    public override string ToString() => $"MailboxCredentialRecord {{ Id = {Id}, Hash = <redacted> }}";
}

/// <summary>
/// Persistence for mailbox app credentials. The Postgres provider implements it; with none registered the module denies every login.
/// An implementation never sees a secret, only the hash.
/// </summary>
public interface IMailboxCredentialStore
{
    /// <summary>
    /// Stores a new credential unless the mailbox already has <paramref name="activeCap"/> active ones at <paramref name="now"/>.
    /// The count and the insert are one atomic step. Returns false when the cap is reached.
    /// </summary>
    Task<bool> TryAddAsync(MailboxCredentialRecord record, int activeCap, DateTimeOffset now, CancellationToken ct);

    /// <summary>The credentials of a mailbox that are active at <paramref name="now"/>.</summary>
    Task<IReadOnlyList<MailboxCredentialRecord>> ListActiveAsync(MailboxRef mailbox, DateTimeOffset now, CancellationToken ct);

    /// <summary>One credential by id (any state), or null.</summary>
    Task<MailboxCredentialRecord?> FindAsync(Guid credentialId, CancellationToken ct);

    /// <summary>Marks one credential revoked. Returns false when it does not exist or was already revoked.</summary>
    Task<bool> RevokeAsync(Guid credentialId, DateTimeOffset now, CancellationToken ct);
}

/// <summary>Who asks the Identity-side credential service to act. The authenticated caller layer builds one; agents never do.</summary>
public abstract record MailboxCredentialCaller
{
    /// <summary>The owner, who may manage the credentials of every mailbox.</summary>
    public static MailboxCredentialCaller Owner { get; } = new OwnerCaller();

    /// <summary>The authenticated owner principal of one mailbox, who may manage only that mailbox's credentials.</summary>
    public static MailboxCredentialCaller ForMailbox(MailboxRef mailbox) => new MailboxOwnerCaller(Normalize(mailbox));

    internal static MailboxRef Normalize(MailboxRef mailbox) =>
        new(mailbox.Domain.Trim().ToLowerInvariant(), mailbox.LocalPart.Trim().ToLowerInvariant());

    internal abstract bool MayManage(MailboxRef mailbox);

    private sealed record OwnerCaller : MailboxCredentialCaller
    {
        internal override bool MayManage(MailboxRef mailbox) => true;
    }

    private sealed record MailboxOwnerCaller(MailboxRef Mailbox) : MailboxCredentialCaller
    {
        internal override bool MayManage(MailboxRef mailbox) => Mailbox == Normalize(mailbox);
    }
}

/// <summary>A credential in a listing: ids and labels only, never a secret or a hash.</summary>
public sealed record MailboxCredentialSummary(Guid CredentialId, string Label, DateTimeOffset CreatedAt, DateTimeOffset? ExpiresAt);

/// <summary>Thrown when the caller may not manage the mailbox, or a limit (label, active-credential cap) refuses the request.</summary>
public sealed class MailboxCredentialRefusedException(string message) : InvalidOperationException(message);

/// <summary>
/// The Identity-side entry for managing mailbox app credentials: the only path that checks who is asking. The owner may manage every
/// mailbox, a mailbox's own authenticated owner principal only its own. Every method is audited, and none returns or logs a secret
/// except <see cref="IssueAsync"/>, which returns the new secret once.
/// </summary>
public interface IMailboxCredentialService
{
    /// <summary>Issues a credential. <paramref name="lifetime"/> null uses the configured default (no expiry unless one is set).</summary>
    Task<MailboxCredentialIssue> IssueAsync(
        MailboxCredentialCaller caller, MailboxRef mailbox, string label, TimeSpan? lifetime, CancellationToken ct);

    /// <summary>Revokes one credential. False when it does not exist, was already revoked, or the caller may not manage its mailbox.</summary>
    Task<bool> RevokeAsync(MailboxCredentialCaller caller, Guid credentialId, CancellationToken ct);

    /// <summary>Lists the active credentials of a mailbox (ids and labels only).</summary>
    Task<IReadOnlyList<MailboxCredentialSummary>> ListAsync(MailboxCredentialCaller caller, MailboxRef mailbox, CancellationToken ct);
}
