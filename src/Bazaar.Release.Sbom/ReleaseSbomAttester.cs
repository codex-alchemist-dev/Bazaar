using Bazaar.UpdateFeed;

namespace Bazaar.Release.Sbom;

/// <summary>
/// Generates the SBOM for a release and signs it together with the archives, through the existing update-feed signer. This module holds
/// no key and creates none (doc 48: key custody is the owner's decision); a missing or refusing signer stops the publish.
/// </summary>
public sealed class ReleaseSbomAttester(ISbomGenerator generator, IUpdateFeedSigner signer, SbomOptions options) : IReleaseSbomAttester
{
    /// <inheritdoc />
    public async ValueTask<SignedSbom> AttestAsync(string version, IReadOnlyList<SbomArchive> archives, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentNullException.ThrowIfNull(archives);
        if (archives.Count == 0)
        {
            throw new SbomException("there are no archives to bind the SBOM to");
        }

        var document = await generator.GenerateAsync(new SbomSubject(options.ProductName, version), cancellationToken).ConfigureAwait(false);
        var sorted = archives.OrderBy(a => a.Name, StringComparer.Ordinal).ToArray();
        var digest = SbomAttestation.BoundDigest(version, document.Sha256Hex, sorted);
        UpdateFeedSignature signature;
        try
        {
            signature = await signer.SignAsync(digest, cancellationToken).ConfigureAwait(false);
        }
        catch (UpdateFeedSigningException e)
        {
            throw new SbomException("the SBOM could not be signed: " + e.Message);
        }

        return new SignedSbom(document.Json, new SbomAttestation(version, document.Sha256Hex, sorted, signature.KeyFingerprint, Convert.ToBase64String(signature.Envelope)));
    }
}
