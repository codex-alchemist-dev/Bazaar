using System.Net;

namespace Bazaar.Server.Mail.BuiltIn;

/// <summary>
/// Issues, revokes and verifies per-mailbox app credentials for SMTP submission (and IMAP later). The Identity Service implements it:
/// credentials are stored hashed, revocable, rate-limited and audited there (coordinator decision, reversible). This module only
/// owns the port. With no implementation registered the module uses <see cref="DenyAllMailboxAuthenticator"/>, which denies everything,
/// so submission cannot be used until Identity provides a real one. Port 25 never calls this.
/// </summary>
public interface IMailboxAuthenticator
{
    /// <summary>Issues a new app credential for a mailbox. The secret is returned once and is never stored in clear or logged.</summary>
    Task<MailboxCredentialIssue> IssueAsync(MailboxRef mailbox, string label, CancellationToken ct);

    /// <summary>Revokes one credential. Returns false when it does not exist or was already revoked. Revoking twice is harmless.</summary>
    Task<bool> RevokeAsync(Guid credentialId, CancellationToken ct);

    /// <summary>
    /// Checks a login. The result says only granted or denied: it never says whether the mailbox exists, whether the secret was wrong,
    /// or whether the credential was revoked, and an implementation takes about as long for each.
    /// </summary>
    Task<MailboxAuthResult> VerifyAsync(MailboxAuthAttempt attempt, CancellationToken ct);
}

/// <summary>A freshly issued credential. <see cref="Secret"/> is shown to the operator once; the record never prints it.</summary>
public sealed record MailboxCredentialIssue(Guid CredentialId, string Secret)
{
    /// <inheritdoc />
    public override string ToString() => $"MailboxCredentialIssue {{ CredentialId = {CredentialId}, Secret = <redacted> }}";
}

/// <summary>One login attempt. The user name and the secret never appear in <c>ToString</c> or in a log.</summary>
/// <param name="UserName">The login name the client sent (the full address, by convention).</param>
/// <param name="Secret">The app password the client sent.</param>
/// <param name="Remote">The client address, so the authenticator can rate limit; null when unknown.</param>
public sealed record MailboxAuthAttempt(string UserName, string Secret, IPAddress? Remote)
{
    /// <inheritdoc />
    public override string ToString() => "MailboxAuthAttempt { UserName = <redacted>, Secret = <redacted> }";
}

/// <summary>
/// The outcome of <see cref="IMailboxAuthenticator.VerifyAsync"/>. A denial carries no reason by design, so a caller cannot learn
/// whether a mailbox exists from it.
/// </summary>
public sealed record MailboxAuthResult
{
    private MailboxAuthResult(MailboxRef? mailbox) => Mailbox = mailbox;

    /// <summary>The authenticated mailbox, or null when denied.</summary>
    public MailboxRef? Mailbox { get; }

    /// <summary>True when the login was accepted.</summary>
    public bool Succeeded => Mailbox is not null;

    /// <summary>The single denial value.</summary>
    public static MailboxAuthResult Denied { get; } = new((MailboxRef?)null);

    /// <summary>A granted login for a mailbox.</summary>
    public static MailboxAuthResult Granted(MailboxRef mailbox) => new(mailbox);
}

/// <summary>Thrown by an authenticator that cannot issue credentials (the fail-closed default).</summary>
public sealed class MailboxAuthenticatorUnavailableException()
    : InvalidOperationException("No mailbox authenticator is available; the Identity Service has not provided one.");

/// <summary>The fail-closed default: denies every login and cannot issue credentials, until Identity provides the real authenticator.</summary>
public sealed class DenyAllMailboxAuthenticator : IMailboxAuthenticator
{
    /// <inheritdoc />
    public Task<MailboxCredentialIssue> IssueAsync(MailboxRef mailbox, string label, CancellationToken ct) =>
        Task.FromException<MailboxCredentialIssue>(new MailboxAuthenticatorUnavailableException());

    /// <inheritdoc />
    public Task<bool> RevokeAsync(Guid credentialId, CancellationToken ct) => Task.FromResult(false);

    /// <inheritdoc />
    public Task<MailboxAuthResult> VerifyAsync(MailboxAuthAttempt attempt, CancellationToken ct) =>
        Task.FromResult(MailboxAuthResult.Denied);
}
