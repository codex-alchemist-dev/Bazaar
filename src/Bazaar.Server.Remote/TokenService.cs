using Bazaar.Server.PrivacyAudit;
using Bazaar.Server.Wire.Connection;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Components.Remote;

/// <summary>
/// Rotates refresh credentials and detects reuse (doc 32 section 5). Each successful refresh retires the presented secret and
/// issues a new one whose expiry is the sliding window, capped by the absolute lifetime measured from the device's first
/// credential. Presenting a retired secret revokes the device and audits both the reuse and the revocation.
/// </summary>
/// <remarks>
/// Two presentations of the same live secret at once: the second one loses the rotation race and is handled as reuse. That
/// revokes the device, which is the conservative choice (RFC 9700 section 4.14.2 allows it). A client that retries a refresh
/// must reuse the response it already has, not resend the old secret.
/// </remarks>
public sealed class TokenService(
    IRefreshCredentialStore store,
    IAccessTokenIssuer accessTokens,
    PrivacyAuditRecorder audit,
    IOptions<RemoteTokenOptions> options,
    TimeProvider time,
    IEnumerable<IDeviceRevocationObserver>? observers = null) : ITokenService, IDeviceSignOut
{
    /// <summary>The revision a device is created with. A token that names no revision counts as this one (doc 32, "Token revision").</summary>
    private const int _newDeviceRevision = 1;

    private readonly IDeviceRevocationObserver[] _observers = observers?.ToArray() ?? [];

    private readonly RemoteTokenOptions _options = ValidatedCopy(options);

    public async Task<TokenPair> RefreshAsync(string refresh, DeviceInfo device, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (string.IsNullOrWhiteSpace(refresh))
            throw new TokenRefreshException(TokenRefreshFailure.UnknownCredential);

        var now = time.GetUtcNow();
        var credential = await store.FindByHashAsync(RefreshCredentialSecret.Hash(refresh), ct).ConfigureAwait(false)
            ?? throw new TokenRefreshException(TokenRefreshFailure.UnknownCredential);
        var record = await store.FindDeviceAsync(credential.DeviceId, ct).ConfigureAwait(false)
            ?? throw new TokenRefreshException(TokenRefreshFailure.UnknownCredential);

        // The secret itself is the proof of identity, so reuse is detected whatever the client says about its device.
        if (credential.RetiredAt is not null)
        {
            await RevokeOnReuseAsync(record, credential, now, ct).ConfigureAwait(false);
            throw new TokenRefreshException(TokenRefreshFailure.ReuseDetected);
        }

        if (!string.Equals(record.Class, device.DeviceClass, StringComparison.Ordinal))
            throw new TokenRefreshException(TokenRefreshFailure.UnknownCredential);
        if (record.RevokedAt is not null)
            throw new TokenRefreshException(TokenRefreshFailure.DeviceRevoked);

        // A person who is not active gets nothing, even if a device row slipped through. A missing row is tolerated (the foreign key
        // guarantees one in Postgres); only a row that says suspended or removed refuses.
        if (await store.FindHumanAsync(record.HumanId, ct).ConfigureAwait(false) is { Status: not "active" })
            throw new TokenRefreshException(TokenRefreshFailure.PersonNotActive);

        var absoluteEnd = credential.ChainStartedAt + TimeSpan.FromDays(_options.RefreshAbsoluteDays);
        if (credential.ExpiresAt <= now || absoluteEnd <= now)
            throw new TokenRefreshException(TokenRefreshFailure.ExpiredCredential);

        var nextSecret = RefreshCredentialSecret.Generate();
        var nextExpiresAt = Min(now + TimeSpan.FromDays(_options.RefreshSlidingDays), absoluteEnd);
        var nextId = Guid.CreateVersion7(now);

        // Issue the access token before rotating. If the issuer is unavailable it throws here, and the presented secret stays
        // live for a retry. Rotating first would retire the secret, lose the new one, and make the retry look like reuse.
        var accessExpiresAt = now + TimeSpan.FromMinutes(_options.AccessTokenMinutes);
        var accessToken = accessTokens.Issue(record.Id, record.HumanId, accessExpiresAt, record.Revision);

        var rotated = await store.TryRotateAsync(
            record.Id,
            credential.Id,
            nextId,
            RefreshCredentialSecret.Hash(nextSecret),
            now,
            nextExpiresAt,
            ct).ConfigureAwait(false);

        if (!rotated)
        {
            // Either a concurrent revocation won, or a concurrent refresh already retired this secret.
            var latest = await store.FindDeviceAsync(record.Id, ct).ConfigureAwait(false);
            if (latest?.RevokedAt is not null)
                throw new TokenRefreshException(TokenRefreshFailure.DeviceRevoked);
            await RevokeOnReuseAsync(record, credential, now, ct).ConfigureAwait(false);
            throw new TokenRefreshException(TokenRefreshFailure.ReuseDetected);
        }

        return new TokenPair(accessToken, accessExpiresAt, nextSecret, nextExpiresAt);
    }

    public async Task<TokenPair> IssueAsync(Guid deviceId, Guid humanId, DeviceInfo device, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (deviceId == Guid.Empty || humanId == Guid.Empty || string.IsNullOrWhiteSpace(device.DeviceClass))
            throw new TokenIssueException(TokenIssueFailure.InvalidDevice);
        var existing = await store.FindDeviceAsync(deviceId, ct).ConfigureAwait(false);
        if (existing is not null && (store is not IDeviceSessionStore || existing.HumanId != humanId))
            throw new TokenIssueException(TokenIssueFailure.DeviceAlreadyExists);

        if (await store.FindHumanAsync(humanId, ct).ConfigureAwait(false) is { Status: not "active" })
            throw new TokenIssueException(TokenIssueFailure.PersonNotActive);

        var now = time.GetUtcNow();
        var secret = RefreshCredentialSecret.Generate();
        var refreshExpiresAt = Min(now + TimeSpan.FromDays(_options.RefreshSlidingDays), now + TimeSpan.FromDays(_options.RefreshAbsoluteDays));

        // Issue the access token first: if the issuer is unavailable nothing has been stored, so the caller can retry.
        var accessExpiresAt = now + TimeSpan.FromMinutes(_options.AccessTokenMinutes);
        // A resume bumps the revision, so the token names the revision the device will have; ResumeAsync re-issues it if a race moved it.
        var tokenRevision = existing is null ? _newDeviceRevision : existing.Revision + 1;
        var accessToken = accessTokens.Issue(deviceId, humanId, accessExpiresAt, tokenRevision);

        if (existing is not null)
            return await ResumeAsync((IDeviceSessionStore)store, deviceId, humanId, accessToken, tokenRevision, accessExpiresAt, secret, refreshExpiresAt, now, ct).ConfigureAwait(false);

        try
        {
            await store.CreateDeviceAsync(
                new DeviceRecord(deviceId, humanId, device.DeviceClass, device.DeviceClass, _newDeviceRevision, null),
                Guid.CreateVersion7(now),
                RefreshCredentialSecret.Hash(secret),
                now,
                refreshExpiresAt,
                ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            // A concurrent issue for the same device won the insert.
            throw new TokenIssueException(TokenIssueFailure.DeviceAlreadyExists);
        }

        return new TokenPair(accessToken, accessExpiresAt, secret, refreshExpiresAt);
    }

    /// <summary>
    /// The device exists: resume it when it is live or was signed out and belongs to this human (doc 32 section 5, "Resuming a device",
    /// PROPOSED). A device revoked any other way is refused as an existing device, so the passkey cannot undo that revocation.
    /// </summary>
    private async Task<TokenPair> ResumeAsync(
        IDeviceSessionStore sessions,
        Guid deviceId,
        Guid humanId,
        string accessToken,
        int tokenRevision,
        DateTimeOffset accessExpiresAt,
        string secret,
        DateTimeOffset refreshExpiresAt,
        DateTimeOffset now,
        CancellationToken ct)
    {
        DeviceResumeOutcome outcome;
        try
        {
            outcome = await sessions.TryResumeDeviceAsync(
                deviceId, humanId, Guid.CreateVersion7(now), RefreshCredentialSecret.Hash(secret), now, refreshExpiresAt, ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            throw new TokenIssueException(TokenIssueFailure.DeviceAlreadyExists);
        }

        if (outcome == DeviceResumeOutcome.NotResumable)
            throw new TokenIssueException(TokenIssueFailure.DeviceAlreadyExists);

        // The token must name the revision the resume actually produced. A concurrent change moved it: sign again (the issuer is known to work).
        var resumed = await store.FindDeviceAsync(deviceId, ct).ConfigureAwait(false);
        if (resumed is not null && resumed.Revision != tokenRevision)
            accessToken = accessTokens.Issue(deviceId, humanId, accessExpiresAt, resumed.Revision);

        await audit.DeviceResumedAsync("human:" + humanId.ToString("D"), deviceId.ToString("D"),
            outcome == DeviceResumeOutcome.ResumedAfterSignOut ? "signout" : "live", ct).ConfigureAwait(false);
        return new TokenPair(accessToken, accessExpiresAt, secret, refreshExpiresAt);
    }

    public async Task SignOutDeviceAsync(Guid deviceId, PrincipalRef by, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(by);
        if (store is not IDeviceSessionStore sessions)
        {
            await RevokeDeviceAsync(deviceId, by, ct).ConfigureAwait(false);
            return;
        }

        var device = await store.FindDeviceAsync(deviceId, ct).ConfigureAwait(false)
            ?? throw new KeyNotFoundException("No such device.");
        if (device.RevokedAt is not null)
            return;

        if (!await sessions.SignOutDeviceAsync(deviceId, time.GetUtcNow(), ct).ConfigureAwait(false))
            return;

        await audit.DeviceRevokedAsync(ActorOf(by), deviceId.ToString("D"), "signout", ct).ConfigureAwait(false);
        await NotifyRevokedAsync(deviceId).ConfigureAwait(false);
    }

    public async Task RevokeDeviceAsync(Guid deviceId, PrincipalRef by, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(by);
        var device = await store.FindDeviceAsync(deviceId, ct).ConfigureAwait(false)
            ?? throw new KeyNotFoundException("No such device.");
        if (device.RevokedAt is not null)
            return;

        var now = time.GetUtcNow();
        if (!await store.RevokeDeviceAsync(deviceId, now, ct).ConfigureAwait(false))
            return;

        await audit.DeviceRevokedAsync(ActorOf(by), deviceId.ToString("D"), "revoke_request", ct).ConfigureAwait(false);
        await NotifyRevokedAsync(deviceId).ConfigureAwait(false);
    }

    /// <summary>Revokes the device (idempotent) and audits the reuse. The revocation is audited only when it changed the device.</summary>
    private async Task RevokeOnReuseAsync(DeviceRecord device, RefreshCredentialRecord credential, DateTimeOffset now, CancellationToken ct)
    {
        var actor = "device:" + device.Id.ToString("D");
        if (await store.RevokeDeviceAsync(device.Id, now, ct).ConfigureAwait(false))
        {
            await audit.DeviceRevokedAsync(actor, device.Id.ToString("D"), "refresh_reuse", ct).ConfigureAwait(false);
            await NotifyRevokedAsync(device.Id).ConfigureAwait(false);
        }

        await audit.TokenReuseDetectedAsync(actor, device.Id.ToString("D"), credential.Id.ToString("D"), ct).ConfigureAwait(false);
    }

    private Task NotifyRevokedAsync(Guid deviceId) => DeviceRevocationNotifier.NotifyAsync(_observers, deviceId);

    private static string ActorOf(PrincipalRef by) => by.Kind + ":" + by.Id.ToString("D");

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a <= b ? a : b;

    private static RemoteTokenOptions ValidatedCopy(IOptions<RemoteTokenOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var value = options.Value;
        value.Validate();
        return value;
    }
}
