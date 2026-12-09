using System.Security.Cryptography;
using Android.Security.Keystore;
using Bazaar.Client.SignIn;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;

namespace Bazaar.Client.Android.Session;

/// <summary>
/// Seals the saved session with an AES-256-GCM key that lives in the Android Keystore (doc 32 section 5, "client: Android
/// Keystore"). The key never leaves the Keystore and is not usable by another app. It needs no biometric: the session is a
/// convenience, and every approval still prompts (see <see cref="Approvals.KeystoreDeviceApprovalSigner"/>). Output is a 12-byte
/// IV followed by the ciphertext and tag. UNVERIFIED on device: this head cannot be built in CI.
/// </summary>
public sealed class AndroidSecretProtector : ISecretProtector
{
    private const string Provider = "AndroidKeyStore";
    private const string KeyAlias = "bazaar.session.key";
    private const int IvLength = 12;
    private const int TagBits = 128;

    /// <inheritdoc />
    public byte[] Protect(ReadOnlySpan<byte> plain)
    {
        var cipher = Cipher.GetInstance("AES/GCM/NoPadding")!;
        cipher.Init(Javax.Crypto.CipherMode.EncryptMode, GetOrCreateKey());
        var iv = cipher.GetIV()!;
        var body = cipher.DoFinal(plain.ToArray())!;
        var result = new byte[iv.Length + body.Length];
        iv.CopyTo(result, 0);
        body.CopyTo(result, iv.Length);
        return result;
    }

    /// <inheritdoc />
    public byte[]? Unprotect(ReadOnlySpan<byte> sealedBytes)
    {
        if (sealedBytes.Length <= IvLength)
        {
            return null;
        }

        try
        {
            var store = KeyStore.GetInstance(Provider)!;
            store.Load(null);
            if (store.GetKey(KeyAlias, null) is not IKey key)
            {
                return null;
            }

            var cipher = Cipher.GetInstance("AES/GCM/NoPadding")!;
            cipher.Init(Javax.Crypto.CipherMode.DecryptMode, key, new GCMParameterSpec(TagBits, sealedBytes[..IvLength].ToArray()));
            return cipher.DoFinal(sealedBytes[IvLength..].ToArray());
        }
        catch (Exception ex) when (ex is Java.Lang.Exception or CryptographicException)
        {
            // Another install, a wiped Keystore or damage: the session is gone and the person signs in again.
            return null;
        }
    }

    private static IKey GetOrCreateKey()
    {
        var store = KeyStore.GetInstance(Provider)!;
        store.Load(null);
        if (store.GetKey(KeyAlias, null) is IKey existing)
        {
            return existing;
        }

        var generator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, Provider)!;
        generator.Init(new KeyGenParameterSpec.Builder(KeyAlias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
            .SetBlockModes(KeyProperties.BlockModeGcm)!
            .SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)!
            .SetKeySize(256)!
            .Build());
        return generator.GenerateKey()!;
    }
}
