using System.Buffers.Text;
using Bazaar.Server.Biometric;
using Bazaar.Server.SignIn.WebAuthn.Registration;

namespace Bazaar.Server.DeviceEnrolment.WebAuthn;

/// <summary>
/// The real <see cref="ICredentialAttestor"/> (doc 32 section 5b step 4). It checks a WebAuthn registration with attestation
/// <c>none</c>: client data type <c>webauthn.create</c>, the enrolment challenge, an allowed origin, the rp-id hash, user presence and
/// verification, a credential id equal to the raw id, and an ES256 P-256 key. It reports the credential single-device only when both
/// backup flags are clear. With no attestation chain the credential enrols <b>unattested</b> and with no attested factors, so its factor
/// claims never count for a high-risk action (doc 48 section 8.1). Any failure answers "not valid"; hostile input never throws.
/// </summary>
public sealed class WebAuthnCredentialAttestor(AttestationVerifier verifier) : ICredentialAttestor
{
    private static readonly CredentialRegistration _refused = new(false, false, [], new HashSet<BiometricFactor>(), false, 0);

    /// <inheritdoc />
    public Task<CredentialRegistration> VerifyAsync(byte[] credentialId, byte[] attestation, byte[] clientDataJson, byte[] expectedChallenge, CancellationToken ct = default)
    {
        if (credentialId is not { Length: > 0 } || attestation is not { Length: > 0 } || clientDataJson is not { Length: > 0 }
            || expectedChallenge is not { Length: > 0 })
        {
            return Task.FromResult(_refused);
        }

        var verified = verifier.VerifyParts(credentialId, attestation, clientDataJson, Base64Url.EncodeToString(expectedChallenge));
        if (verified is null)
        {
            return Task.FromResult(_refused);
        }

        var signCount = verified.SignCount is >= 0 and <= uint.MaxValue ? (uint)verified.SignCount : 0u;
        return Task.FromResult(new CredentialRegistration(
            ProofValid: true,
            Attested: false,
            verified.PublicKey,
            new HashSet<BiometricFactor>(),
            SingleDevice: !verified.Synced,
            signCount));
    }
}
