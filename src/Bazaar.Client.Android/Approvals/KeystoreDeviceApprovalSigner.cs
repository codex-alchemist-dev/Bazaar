using System.Security.Cryptography;
using Android.Security.Keystore;
using Bazaar.Client.Approvals;
using Java.Security;
using Java.Security.Spec;

namespace Bazaar.Client.Android.Approvals;

/// <summary>
/// Signs approval payloads with an ECDSA P-256 key held in the Android Keystore (doc 29 Approvals, doc 32 section 5a). The
/// key never leaves the secure hardware. The Keystore returns DER; the approval message uses 64-byte P1363, so the result is
/// converted (<see cref="EcdsaSignatureFormat"/>). Enrolment is separate (doc 32 section 5b, `AndroidApprovalKeyProvisioner`): signing never creates
/// a key, so a device with no enrolled key fails closed.
/// <para>
/// The key requires a fresh strong biometric for every use (doc 32 section 5a "a fresh biometric prompt per signature", doc 29
/// Approvals): <c>SetUserAuthenticationRequired(true)</c> with a validity of 0 seconds, so the Keystore refuses any operation
/// that the BiometricPrompt did not unlock through its <c>CryptoObject</c>. The prompt (<see cref="AndroidBiometricPrompt"/>)
/// primes the <see cref="Signature"/> and, after a recognised biometric, offers it through the shared
/// <see cref="SingleUseAuthorization{T}"/>. This signer only completes that one authorized operation and never
/// signs without it. UNVERIFIED on device: this head cannot be built in CI.
/// </para>
/// </summary>
public sealed class KeystoreDeviceApprovalSigner(string deviceId, SingleUseAuthorization<Signature> authorization) : IDeviceApprovalSigner
{
    /// <summary>Keystore alias of the approval key.</summary>
    public const string KeyAlias = "bazaar.approval.key";

    private const string Provider = "AndroidKeyStore";

    public string DeviceId { get; } = deviceId;

    /// <summary>
    /// True when the approval key exists on this device and the Keystore reports that it needs a strong biometric on every use.
    /// A key created before that rule (no authentication required) is not usable: the pane then says it cannot decide, and
    /// the device must be enrolled again (doc 32 section 5a lifecycle).
    /// </summary>
    public static bool HasKey()
    {
        var store = KeyStore.GetInstance(Provider)!;
        store.Load(null);
        if (!store.ContainsAlias(KeyAlias) || store.GetKey(KeyAlias, null) is not IPrivateKey key)
        {
            return false;
        }

        try
        {
            var factory = KeyFactory.GetInstance(key.Algorithm!, Provider)!;
            return factory.GetKeySpec(key, Java.Lang.Class.FromType(typeof(KeyInfo))) is KeyInfo info
                && info.IsUserAuthenticationRequired
                && info.UserAuthenticationValidityDurationSeconds == 0
                && info.UserAuthenticationType == (int)KeyPropertiesAuthType.BiometricStrong;
        }
        catch (Java.Lang.Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Opens a signature operation on the approval key for the biometric prompt's <c>CryptoObject</c>. Returns null when no usable
    /// key exists. Throws <see cref="KeyPermanentlyInvalidatedException"/> when a biometric was added or removed since
    /// enrolment: the key is then dead and the device must be enrolled again.
    /// </summary>
    public static Signature? PrepareSignature()
    {
        var store = KeyStore.GetInstance(Provider)!;
        store.Load(null);
        if (!store.ContainsAlias(KeyAlias) || store.GetKey(KeyAlias, null) is not IPrivateKey key)
        {
            return null;
        }

        var signature = Signature.GetInstance("SHA256withECDSA")!;
        signature.InitSign(key);
        return signature;
    }

    /// <summary>
    /// Creates a fresh approval key for one enrolment and returns its public key (X.509 SubjectPublicKeyInfo) and the Keystore's key
    /// attestation chain (DER certificates, leaf first), whose attestation challenge is <paramref name="nonce"/> (doc 32 section 5b
    /// steps 2 and 3). Any older key under the alias is replaced: enrolment runs only on a device with no accepted key, and a key from
    /// an earlier failed attempt carries an attestation of the wrong nonce. The key requires a strong biometric on every use and is
    /// invalidated when a biometric is enrolled. The signer never calls this.
    /// </summary>
    public static (byte[] PublicKeySpki, IReadOnlyList<byte[]> Chain) CreateKeyForEnrolment(byte[] nonce)
    {
        ArgumentNullException.ThrowIfNull(nonce);
        var store = KeyStore.GetInstance(Provider)!;
        store.Load(null);
        if (store.ContainsAlias(KeyAlias))
        {
            store.DeleteEntry(KeyAlias);
        }

        var generator = KeyPairGenerator.GetInstance(KeyProperties.KeyAlgorithmEc, Provider)!;
        var spec = new KeyGenParameterSpec.Builder(KeyAlias, KeyStorePurpose.Sign)
            .SetAlgorithmParameterSpec(new ECGenParameterSpec("secp256r1"))!
            .SetDigests(KeyProperties.DigestSha256)!
            .SetUserAuthenticationRequired(true)!
            .SetUserAuthenticationParameters(0, (int)KeyPropertiesAuthType.BiometricStrong)!
            .SetInvalidatedByBiometricEnrollment(true)!
            .SetAttestationChallenge(nonce)!
            .Build();
        generator.Initialize(spec);
        generator.GenerateKeyPair();

        var certificates = store.GetCertificateChain(KeyAlias) ?? [];
        var chain = certificates.Select(c => c.GetEncoded()!).ToList();
        return (store.GetCertificate(KeyAlias)!.PublicKey!.GetEncoded()!, chain);
    }

    public ValueTask<byte[]> SignAsync(ReadOnlyMemory<byte> canonicalPayload, CancellationToken cancellationToken)
    {
        // The one operation the biometric prompt just unlocked. None (no fresh prompt, already used, expired) means refuse.
        var signature = authorization.Take()
            ?? throw new CryptographicException("No fresh biometric authorization for this signature.");
        signature.Update(canonicalPayload.ToArray());
        return ValueTask.FromResult(EcdsaSignatureFormat.DerToP1363(signature.Sign()!));
    }
}
