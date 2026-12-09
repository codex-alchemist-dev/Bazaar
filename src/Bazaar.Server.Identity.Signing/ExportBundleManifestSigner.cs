using Bazaar.Server.ExportFramework;
using Cdax.Identity.Signing;

namespace Bazaar.Server.Identity.Signing;

/// <summary>
/// Signs export bundle manifests with Identity's <c>export</c> key (the key <see cref="ExportSnapshotSigner"/> uses). Only an ECDSA P-256
/// key is accepted: the bundle format is fixed to P-256 and the service never substitutes another algorithm, so any other key refuses.
/// </summary>
public sealed class ExportBundleManifestSigner(ISigningKeyService keys) : IBundleManifestSigner
{
    private const string _actor = "export-bundle-manifest-signer";

    /// <summary>Error code when the key service refuses or the key is not ECDSA P-256.</summary>
    public const string KeyRefused = "signing_key_refused";

    /// <inheritdoc />
    public async ValueTask<bool> IsAvailableAsync(CancellationToken ct)
    {
        try
        {
            await SigningBootstrap.EnsureAsync(keys, ExportSnapshotSigner.Purpose, _actor, ct).ConfigureAwait(false);
            var key = await keys.GetPublicKeyAsync(ExportSnapshotSigner.Purpose, _actor, ct).ConfigureAwait(false);
            return key.Algorithm == SigningAlgorithm.EcdsaP256Sha256;
        }
        catch (SigningKeyException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public async ValueTask<ManifestSignatureResult> SignManifestAsync(ReadOnlyMemory<byte> manifest, CancellationToken ct)
    {
        try
        {
            await SigningBootstrap.EnsureAsync(keys, ExportSnapshotSigner.Purpose, _actor, ct).ConfigureAwait(false);
            var result = await keys.SignAsync(ExportSnapshotSigner.Purpose, manifest, _actor, ct).ConfigureAwait(false);
            if (result.Algorithm != SigningAlgorithm.EcdsaP256Sha256)
            {
                return ManifestSignatureResult.Failed(KeyRefused);
            }

            var all = await keys.ListAsync(ExportSnapshotSigner.Purpose, _actor, ct).ConfigureAwait(false);
            var key = all.FirstOrDefault(k => k.Version == result.Version);
            return key is null ? ManifestSignatureResult.Failed(KeyRefused) : ManifestSignatureResult.Success(result.Signature, key.PublicKey);
        }
        catch (SigningKeyException)
        {
            return ManifestSignatureResult.Failed(KeyRefused);
        }
    }
}
