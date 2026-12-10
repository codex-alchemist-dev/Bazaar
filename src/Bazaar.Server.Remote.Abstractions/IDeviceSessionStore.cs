using Bazaar.Server.Wire.Connection;

namespace Bazaar.Server.Components.Remote;

/// <summary>What <see cref="IDeviceSessionStore.TryResumeDeviceAsync"/> did.</summary>
public enum DeviceResumeOutcome
{
    /// <summary>The device is not resumable: it is revoked for a reason other than sign-out, or it belongs to another human. Nothing changed.</summary>
    NotResumable,

    /// <summary>The device was not revoked. Its live credential was retired and a fresh one issued.</summary>
    Resumed,

    /// <summary>The device was signed out. It is live again (revocation cleared, revision bumped) with a fresh credential.</summary>
    ResumedAfterSignOut,
}

/// <summary>
/// Sign-out and resume for a device (doc 32 section 5, "Resuming a device", PROPOSED). A separate port so existing
/// <see cref="IRefreshCredentialStore"/> implementers keep compiling; the token service uses it when the store also implements it.
/// </summary>
public interface IDeviceSessionStore
{
    /// <summary>Revokes the device like <see cref="IRefreshCredentialStore.RevokeDeviceAsync"/> and records the reason <c>signout</c>, which makes it resumable. Returns false when it was already revoked.</summary>
    Task<bool> SignOutDeviceAsync(Guid deviceId, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>
    /// In one transaction: when the device belongs to <paramref name="humanId"/> and is either not revoked or revoked by a sign-out, retires any
    /// live credential, clears the revocation (bumping <c>revision</c>) and inserts the new live credential.
    /// </summary>
    Task<DeviceResumeOutcome> TryResumeDeviceAsync(
        Guid deviceId,
        Guid humanId,
        Guid credentialId,
        byte[] hash,
        DateTimeOffset now,
        DateTimeOffset expiresAt,
        CancellationToken ct = default);
}

/// <summary>Signs a device out so the same passkey can resume it (doc 32 section 5, PROPOSED). Implemented by the token service beside <see cref="ITokenService"/>.</summary>
public interface IDeviceSignOut
{
    /// <summary>Revokes the device with the reason <c>signout</c>. Idempotent, like <see cref="ITokenService.RevokeDeviceAsync"/>.</summary>
    Task SignOutDeviceAsync(Guid deviceId, PrincipalRef by, CancellationToken ct = default);
}
