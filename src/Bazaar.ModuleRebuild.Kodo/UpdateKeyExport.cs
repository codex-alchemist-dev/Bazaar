using System.Text.Json;
using Cdax.Identity.Signing;

namespace Bazaar.ModuleRebuild.Kodo;

/// <summary>
/// Writes the update key's public half where the operator can pick it up (BAZAAR-COMPONENTS section 3, PROPOSED). Public data only, and it
/// never creates a key: with no key it writes nothing. It never touches the sentinel's trusted keys file.
/// </summary>
public static class UpdateKeyExport
{
    /// <summary>Writes <c>{keyId, algorithm, publicKey, fingerprint}</c> to <paramref name="path"/>. False when no key exists.</summary>
    public static async Task<bool> WriteAsync(ISigningKeyService keys, string keyId, string path, CancellationToken ct)
    {
        SigningKeyInfo info;
        try
        {
            info = await keys.GetPublicKeyAsync(IdentityRuntimeSigner.Purpose, "module-rebuild", ct).ConfigureAwait(false);
        }
        catch (SigningKeyException)
        {
            return false;
        }

        var temp0 = path + ".tmp";
        await using (var stream = File.Create(temp0))
        await using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("keyId", keyId);
            writer.WriteString("algorithm", "ecdsa-p256-sha256");
            writer.WriteString("publicKey", Convert.ToBase64String(info.PublicKey));
            writer.WriteString("fingerprint", info.Fingerprint);
            writer.WriteEndObject();
        }

        File.Move(temp0, path, overwrite: true);
        return true;
    }
}
