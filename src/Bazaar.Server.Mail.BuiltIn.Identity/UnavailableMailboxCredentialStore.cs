namespace Bazaar.Server.Mail.BuiltIn.Identity;

/// <summary>
/// The store when no provider is composed: nothing is stored, so no login can succeed and no credential can be issued.
/// The Identity module registers it as its default (fail closed), and a provider replaces it.
/// </summary>
public sealed class UnavailableMailboxCredentialStore : IMailboxCredentialStore
{
    /// <inheritdoc />
    public Task<bool> TryAddAsync(MailboxCredentialRecord record, int activeCap, DateTimeOffset now, CancellationToken ct) =>
        Task.FromException<bool>(new MailboxAuthenticatorUnavailableException());

    /// <inheritdoc />
    public Task<IReadOnlyList<MailboxCredentialRecord>> ListActiveAsync(MailboxRef mailbox, DateTimeOffset now, CancellationToken ct) =>
        Task.FromException<IReadOnlyList<MailboxCredentialRecord>>(new MailboxAuthenticatorUnavailableException());

    /// <inheritdoc />
    public Task<MailboxCredentialRecord?> FindAsync(Guid credentialId, CancellationToken ct) => Task.FromResult<MailboxCredentialRecord?>(null);

    /// <inheritdoc />
    public Task<bool> RevokeAsync(Guid credentialId, DateTimeOffset now, CancellationToken ct) => Task.FromResult(false);
}
