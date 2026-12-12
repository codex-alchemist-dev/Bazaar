using System.Security.Cryptography;
using System.Text;
using Bazaar.Approvals;
using Bazaar.Client.Approvals;

namespace Bazaar.Client.Skills;

/// <summary>Why the gate did not send an approval, or how the server answered one it sent.</summary>
public enum SkillApprovalRefusal
{
    /// <summary>The request did not come from the card's own button.</summary>
    NotFromCard,

    /// <summary>The version is not reviewed, or the name or digest is malformed.</summary>
    InvalidVersion,

    /// <summary>The person cancelled the biometric prompt.</summary>
    BiometricCancelled,

    /// <summary>The biometric failed or is unavailable.</summary>
    BiometricFailed,

    /// <summary>The device key could not sign.</summary>
    SigningFailed,

    /// <summary>This name and digest were already signed on this device. A signed approval is never replayed.</summary>
    AlreadyDecided,

    /// <summary>The approval was signed and sent, and the server did not accept it. It is not resent.</summary>
    ServerRefused,
}

/// <summary>Outcome of one approval attempt. <see cref="ServerStatus"/> is set once a signed approval was sent.</summary>
public sealed record SkillApprovalResult(SkillApprovalRefusal? Refusal, SkillsCallStatus? ServerStatus = null)
{
    /// <summary>True when the server accepted the signed approval.</summary>
    public bool IsApproved => Refusal is null;
}

/// <summary>
/// The owner's device side of a skill approval (doc 99 sections 3.7 and 3.8, doc 32 section 5a), built like the Talent tool grant gate (doc 25).
/// Only a tap on the card counts; it asks for a fresh biometric, then the device approval key signs an <see cref="OwnerPayload"/> for action
/// <c>skills.approve</c> whose args hash is SHA-256 of <c>skill:&lt;name&gt;</c>, a newline and the digest, valid for five minutes with a fresh
/// nonce, and sends it once. There is no signed "deny": declining means doing nothing.
/// </summary>
public sealed class SkillApprovalGate(
    IBiometricPrompt biometric,
    IDeviceApprovalSigner signer,
    ISkillsPort port,
    Guid humanId,
    TimeProvider? clock = null)
{
    /// <summary>The owner-signed action name. Equals the server's <c>SkillService.ApproveAction</c>.</summary>
    public const string Action = "skills.approve";

    /// <summary>How long a signed approval stays valid. At most the server's default ceiling of five minutes.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private readonly IBiometricPrompt _biometric = biometric ?? throw new ArgumentNullException(nameof(biometric));
    private readonly IDeviceApprovalSigner _signer = signer ?? throw new ArgumentNullException(nameof(signer));
    private readonly ISkillsPort _port = port ?? throw new ArgumentNullException(nameof(port));
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private readonly HashSet<string> _signed = new(StringComparer.Ordinal);

    /// <summary>The args hash the server expects: SHA-256 of <c>skill:&lt;name&gt;</c>, a newline and the digest. Same as <c>SkillService.ArgsHashFor</c>.</summary>
    public static byte[] ArgsHashFor(string name, string digest) =>
        SHA256.HashData(Encoding.UTF8.GetBytes("skill:" + name + "\n" + digest));

    /// <summary>Runs one approval: validate, biometric, sign, send.</summary>
    public async ValueTask<SkillApprovalResult> ApproveAsync(SkillVersionInfo version, ApprovalInputSource source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(version);
        if (source != ApprovalInputSource.CardButton)
        {
            return new(SkillApprovalRefusal.NotFromCard);
        }

        if (version.State != SkillVersionState.Reviewed || !Bazaar.Skills.SkillDigest.IsValidName(version.Name) || !IsDigest(version.Digest))
        {
            return new(SkillApprovalRefusal.InvalidVersion);
        }

        var key = version.Name + "\n" + version.Digest;
        lock (_gate)
        {
            if (!_signed.Add(key))
            {
                return new(SkillApprovalRefusal.AlreadyDecided);
            }
        }

        var approvalId = Guid.NewGuid();
        var hash = ArgsHashFor(version.Name, version.Digest);
        BiometricOutcome outcome;
        try
        {
            outcome = await _biometric.AuthenticateAsync(
                new BiometricRequest(approvalId, Convert.ToHexStringLower(hash), "Approve skill", $"{version.Name} at {version.ShortDigest}"),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            outcome = BiometricOutcome.Cancelled;
        }
#pragma warning disable CA1031 // Any prompt failure means no biometric success.
        catch (Exception)
#pragma warning restore CA1031
        {
            outcome = BiometricOutcome.Failed;
        }

        if (outcome != BiometricOutcome.Succeeded)
        {
            Forget(key);
            return new(outcome == BiometricOutcome.Cancelled ? SkillApprovalRefusal.BiometricCancelled : SkillApprovalRefusal.BiometricFailed);
        }

        var now = _clock.GetUtcNow();
        var payload = new OwnerPayload(Action, approvalId, hash, null, humanId, _signer.DeviceId, now, now + Lifetime, RandomNumberGenerator.GetBytes(OwnerSignedPayload.NonceLength));
        byte[] signature;
        try
        {
            signature = await _signer.SignAsync(OwnerSignedPayload.Build(payload), cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A signing failure sends nothing; the reason is not trusted detail.
        catch (Exception)
#pragma warning restore CA1031
        {
            Forget(key);
            return new(SkillApprovalRefusal.SigningFailed);
        }

        // Sent once. Whatever the answer, this device does not sign this name and digest again.
        var status = await _port.ApproveAsync(version.Name, version.Digest, payload, signature, cancellationToken).ConfigureAwait(false);
        return status == SkillsCallStatus.Ok ? new(null, status) : new(SkillApprovalRefusal.ServerRefused, status);
    }

    private static bool IsDigest(string digest) => digest is { Length: 64 } && digest.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    private void Forget(string key)
    {
        lock (_gate)
        {
            _signed.Remove(key);
        }
    }
}
