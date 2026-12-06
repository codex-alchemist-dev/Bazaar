using Cdax.Identity.Signing;
using Cdax.Kodo.Sentinel;

namespace Bazaar.ModuleRebuild.Kodo;

/// <summary>The signing key service refused to sign a runtime record (no key, a closed approval gate, a sealed store). Nothing is staged.</summary>
public sealed class RuntimeSigningRefusedException(string message, Exception? inner = null) : InvalidOperationException(message, inner);

/// <summary>
/// Signs runtime manifests and slot pointers with Identity's <c>update</c> key (doc 46 section 6.3 with the key custody of doc 14): the private
/// key stays inside the signing service, and Kodo's trust root holds the matching public key under <see cref="KeyId"/>. The signature is the raw
/// ECDSA P-256 / IEEE P1363 one the trust root's <c>ecdsa-p256-sha256</c> verifier expects. This signer never creates the key: making it is the
/// owner's custody step, so with no key it refuses.
/// </summary>
public sealed class IdentityRuntimeSigner(ISigningKeyService keys, string keyId) : IAsyncRuntimeSigner
{
    /// <summary>The key purpose in the signing service.</summary>
    public const string Purpose = "update";

    private const string _actor = "module-rebuild";

    /// <inheritdoc />
    public string KeyId { get; } = string.IsNullOrWhiteSpace(keyId) ? throw new ArgumentException("A key id is required.", nameof(keyId)) : keyId;

    /// <inheritdoc />
    public async ValueTask<string> SignAsync(ReadOnlyMemory<byte> message, CancellationToken cancellationToken)
    {
        try
        {
            var result = await keys.SignAsync(Purpose, message, _actor, cancellationToken).ConfigureAwait(false);
            return Convert.ToBase64String(result.Signature);
        }
        catch (SigningKeyException e)
        {
            throw new RuntimeSigningRefusedException("The signing key service refused: " + e.Reason, e);
        }
    }
}
