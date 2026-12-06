using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bazaar.Server.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Mail.BuiltIn.Identity;

/// <summary>
/// The Identity-side implementation of <see cref="IMailboxAuthenticator"/> and of <see cref="IMailboxCredentialService"/> (doc 22
/// WP9, "Mailbox auth port"; PROPOSED). A credential is a random 32-byte secret shown once as <c>bmc_&lt;id8&gt;_&lt;base64url&gt;</c>
/// (the id part is not secret and names the credential for revoke). Only an HMAC-SHA256 of the secret is stored, keyed by an
/// installation key held in <see cref="Bazaar.Secrets.ISecretStore"/> and bound to the mailbox, so a stored hash cannot be reversed or
/// replayed on another mailbox. Every login failure returns the one <see cref="MailboxAuthResult.Denied"/>: the same work is done
/// whether the mailbox is unknown, the secret wrong, the credential revoked or expired, or the login rate limited.
/// Audit rows carry ids, counts and keyed tags only, never a secret, a hash or an address.
/// </summary>
public sealed class IdentityMailboxAuthenticator : IMailboxAuthenticator, IMailboxCredentialService, IDisposable
{
    private const string _hashContext = "bazaar.mail.credential.v1";
    private const int _maxUserName = 320;
    private const int _maxSecret = 256;
    private static readonly byte[] _dummyHash = new byte[32];
    private static readonly MailboxRef _noMailbox = new("invalid", "invalid");

    private readonly IMailboxCredentialStore _store;
    private readonly CredentialKeyProvider _keys;
    private readonly IIdentityAudit? _audit;
    private readonly TimeProvider _clock;
    private readonly MailboxCredentialOptions _options;
    private readonly ILogger _logger;
    private readonly FailureWindowLimiter<string> _mailboxFailures;
    private readonly FailureWindowLimiter<IPAddress> _addressFailures;

    internal IdentityMailboxAuthenticator(
        IMailboxCredentialStore store,
        CredentialKeyProvider keys,
        IIdentityAudit? audit,
        TimeProvider clock,
        MailboxCredentialOptions options,
        ILogger logger)
    {
        _store = store;
        _keys = keys;
        _audit = audit;
        _clock = clock;
        _options = options;
        _logger = logger;
        _mailboxFailures = new FailureWindowLimiter<string>(options.MailboxLimit, options.Window, clock);
        _addressFailures = new FailureWindowLimiter<IPAddress>(options.AddressLimit, options.Window, clock);
    }

    /// <summary>Creates the authenticator. Used by the composition extension and by tests.</summary>
    internal static IdentityMailboxAuthenticator Create(
        IMailboxCredentialStore store,
        Bazaar.Secrets.ISecretStore? secrets,
        IIdentityAudit? audit,
        TimeProvider clock,
        MailboxCredentialOptions options,
        ILogger<IdentityMailboxAuthenticator> logger) =>
        new(store, new CredentialKeyProvider(secrets), audit, clock, options, logger);

    /// <inheritdoc />
    public void Dispose() => _keys.Dispose();

    // The port. In-process only: server code reaches it, an agent never does. The checked entry is IMailboxCredentialService.

    /// <inheritdoc />
    Task<MailboxCredentialIssue> IMailboxAuthenticator.IssueAsync(MailboxRef mailbox, string label, CancellationToken ct) =>
        IssueAsync(MailboxCredentialCaller.Owner, mailbox, label, lifetime: null, ct);

    /// <inheritdoc />
    Task<bool> IMailboxAuthenticator.RevokeAsync(Guid credentialId, CancellationToken ct) =>
        RevokeAsync(MailboxCredentialCaller.Owner, credentialId, ct);

    /// <inheritdoc />
    public async Task<MailboxCredentialIssue> IssueAsync(
        MailboxCredentialCaller caller, MailboxRef mailbox, string label, TimeSpan? lifetime, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var normalized = Validate(mailbox);
        var cleanLabel = ValidateLabel(label);
        if (!caller.MayManage(normalized))
        {
            throw new MailboxCredentialRefusedException("The caller may not manage this mailbox.");
        }

        var life = lifetime ?? _options.DefaultLifetime;
        if (life is { } l && l <= TimeSpan.Zero)
        {
            throw new MailboxCredentialRefusedException("A credential lifetime must be positive.");
        }

        if (_audit is null)
        {
            // Audit first (doc 14): with no audit seam nothing is issued.
            throw new MailboxAuthenticatorUnavailableException();
        }

        var key = await _keys.GetAsync(ct).ConfigureAwait(false);
        var now = _clock.GetUtcNow();
        var id = Guid.NewGuid();
        var secret = NewSecret(id);
        var record = new MailboxCredentialRecord(id, normalized, cleanLabel, Hash(key, normalized, secret), now, life is { } span ? now + span : null, null);

        if (!await _store.TryAddAsync(record, _options.ActiveCap, now, ct).ConfigureAwait(false))
        {
            throw new MailboxCredentialRefusedException("This mailbox already has the most credentials it may hold; revoke one first.");
        }

        try
        {
            await _audit.AppendAsync("mail.credential.issued", Payload(w =>
            {
                w.WriteString("credential_id", id);
                w.WriteString("mailbox_tag", Tag(key, "mailbox", normalized.Address));
                w.WriteNumber("label_len", cleanLabel.Length);
                w.WriteBoolean("expires", record.ExpiresAt is not null);
                w.WriteString("by", caller == MailboxCredentialCaller.Owner ? "owner" : "mailbox_owner");
            }), ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // The audit write failed, so the secret is never released: take the credential back.
            await _store.RevokeAsync(id, now, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        return new MailboxCredentialIssue(id, secret);
    }

    /// <inheritdoc />
    public async Task<bool> RevokeAsync(MailboxCredentialCaller caller, Guid credentialId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var record = await _store.FindAsync(credentialId, ct).ConfigureAwait(false);

        // A caller that may not manage the mailbox gets the same answer as for an id that does not exist.
        if (record is null || !caller.MayManage(record.Mailbox))
        {
            return false;
        }

        if (!await _store.RevokeAsync(credentialId, _clock.GetUtcNow(), ct).ConfigureAwait(false))
        {
            return false;
        }

        if (_audit is not null)
        {
            try
            {
                // The revoke has taken effect already (the safe direction), so a failed audit write is logged and not rethrown.
                await _audit.AppendAsync("mail.credential.revoked", Payload(w =>
                {
                    w.WriteString("credential_id", credentialId);
                    w.WriteString("by", caller == MailboxCredentialCaller.Owner ? "owner" : "mailbox_owner");
                }), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.AuditFailed(ex, "revoked");
            }
        }

        return true;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MailboxCredentialSummary>> ListAsync(MailboxCredentialCaller caller, MailboxRef mailbox, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var normalized = Validate(mailbox);
        if (!caller.MayManage(normalized))
        {
            throw new MailboxCredentialRefusedException("The caller may not manage this mailbox.");
        }

        var active = await _store.ListActiveAsync(normalized, _clock.GetUtcNow(), ct).ConfigureAwait(false);
        return [.. active.Select(c => new MailboxCredentialSummary(c.Id, c.Label, c.CreatedAt, c.ExpiresAt))];
    }

    /// <inheritdoc />
    public async Task<MailboxAuthResult> VerifyAsync(MailboxAuthAttempt attempt, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        byte[] key;
        IReadOnlyList<MailboxCredentialRecord> candidates;
        var parsed = TryParse(attempt.UserName);
        var mailbox = parsed ?? _noMailbox;
        var secret = attempt.Secret is { Length: > 0 and <= _maxSecret } s ? s : string.Empty;
        try
        {
            key = await _keys.GetAsync(ct).ConfigureAwait(false);
            candidates = await _store.ListActiveAsync(mailbox, _clock.GetUtcNow(), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // No key or no store means no login, never a guess. The reason is not given to the caller.
            _logger.VerifyUnavailable(ex);
            return MailboxAuthResult.Denied;
        }

        // The same work for every outcome: one hash, one compare per live credential plus one against a dummy, then the limit checks.
        var presented = Hash(key, mailbox, secret);
        var now = _clock.GetUtcNow();
        var matched = false;
        foreach (var candidate in candidates)
        {
            matched |= CryptographicOperations.FixedTimeEquals(presented, candidate.Hash) && candidate.IsActive(now);
        }

        _ = CryptographicOperations.FixedTimeEquals(presented, _dummyHash);
        var remote = attempt.Remote is { } r ? Normalize(r) : null;
        var addressBlocked = remote is not null && _addressFailures.IsBlocked(remote);
        var mailboxKnown = candidates.Count > 0;
        var mailboxBlocked = mailboxKnown && _mailboxFailures.IsBlocked(mailbox.Address);

        if (matched && parsed is not null && !addressBlocked && !mailboxBlocked)
        {
            return MailboxAuthResult.Granted(mailbox);
        }

        await RecordFailureAsync(key, mailbox, remote, mailboxKnown, addressBlocked || mailboxBlocked, ct).ConfigureAwait(false);
        return MailboxAuthResult.Denied;
    }

    private async Task RecordFailureAsync(
        byte[] key, MailboxRef mailbox, IPAddress? remote, bool mailboxKnown, bool wasBlocked, CancellationToken ct)
    {
        // A blocked login still counts, so a client that keeps trying keeps the lock. Mailboxes that do not exist are not tracked
        // (bounded memory); the client address is, so guessing names is limited as well.
        var addressFailures = remote is null ? 0 : _addressFailures.RecordFailure(remote);
        var mailboxFailures = mailboxKnown ? _mailboxFailures.RecordFailure(mailbox.Address) : 0;
        var lockedNow = !wasBlocked && (addressFailures == _options.AddressLimit || mailboxFailures == _options.MailboxLimit);

        // One row for the first failure of a key in a window and one when it locks: the log shows an attack without being flooded by it.
        if (_audit is null || !(addressFailures == 1 || mailboxFailures == 1 || lockedNow))
        {
            return;
        }

        try
        {
            await _audit.AppendAsync("mail.credential.verify_failed", Payload(w =>
            {
                w.WriteNumber("address_failures", addressFailures);
                w.WriteNumber("mailbox_failures", mailboxFailures);
                w.WriteBoolean("locked", lockedNow);
                w.WriteString("mailbox_tag", mailboxKnown ? Tag(key, "mailbox", mailbox.Address) : "none");
                w.WriteString("remote_tag", remote is null ? "none" : Tag(key, "remote", remote.ToString()));
            }), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A failed audit write must not turn a denial into an error, and never carries the attempt.
            _logger.AuditFailed(ex, "verify_failed");
        }
    }

    private static MailboxRef? TryParse(string? userName)
    {
        if (string.IsNullOrWhiteSpace(userName) || userName.Length > _maxUserName)
        {
            return null;
        }

        var at = userName.LastIndexOf('@');
        if (at <= 0 || at == userName.Length - 1)
        {
            return null;
        }

        var local = userName[..at].Trim().ToLowerInvariant();
        var domain = userName[(at + 1)..].Trim().ToLowerInvariant();
        return local.Length == 0 || domain.Length == 0 || local.Contains('@', StringComparison.Ordinal) ? null : new MailboxRef(domain, local);
    }

    private static MailboxRef Validate(MailboxRef mailbox)
    {
        var normalized = MailboxCredentialCaller.Normalize(mailbox);
        if (normalized.Domain.Length is 0 or > 253 || normalized.LocalPart.Length is 0 or > 64
            || normalized.LocalPart.Contains('@', StringComparison.Ordinal))
        {
            throw new MailboxCredentialRefusedException("The mailbox address is not valid.");
        }

        return normalized;
    }

    private string ValidateLabel(string label)
    {
        var clean = (label ?? string.Empty).Trim();
        if (clean.Length == 0 || clean.Length > _options.LabelMax || clean.Any(char.IsControl))
        {
            throw new MailboxCredentialRefusedException($"A label is 1 to {_options.LabelMax} characters with no control characters.");
        }

        return clean;
    }

    private static string NewSecret(Guid id) =>
        "bmc_" + id.ToString("N", CultureInfo.InvariantCulture)[..8] + "_" + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    private static byte[] Hash(byte[] key, MailboxRef mailbox, string secret) =>
        HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"{_hashContext}\0{mailbox.Domain}\0{mailbox.LocalPart}\0{secret}"));

    /// <summary>A keyed, non-reversible tag for the audit log: it links rows about one subject without naming it.</summary>
    private static string Tag(byte[] key, string purpose, string value) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"{_hashContext}\0tag\0{purpose}\0{value}")).AsSpan(0, 8));

    private static IPAddress Normalize(IPAddress remote) => remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote;

    private static string Payload(Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}

internal static partial class MailboxCredentialLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "The mailbox credential key or store is unavailable; the login was denied.")]
    public static partial void VerifyUnavailable(this ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The audit write for mail.credential.{Event} failed.")]
    public static partial void AuditFailed(this ILogger logger, Exception exception, string @event);
}
