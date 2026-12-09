namespace Bazaar.Server.ExportFramework;

/// <summary>A manifest signature in the shape the bundle verifier reads: ECDSA P-256 over SHA-256, plus the key that made it.</summary>
/// <param name="Ok">True when signed.</param>
/// <param name="Signature">The fixed-size (IEEE P1363) signature, as <c>manifest.sig</c> holds it.</param>
/// <param name="PublicKey">The signing key as DER SubjectPublicKeyInfo, as <c>manifest.pub</c> holds it.</param>
/// <param name="ErrorCode">The refusal code when not signed.</param>
public readonly record struct ManifestSignatureResult(bool Ok, byte[]? Signature, byte[]? PublicKey, string? ErrorCode)
{
    /// <summary>A successful signature.</summary>
    public static ManifestSignatureResult Success(byte[] signature, byte[] publicKey) => new(true, signature, publicKey, null);

    /// <summary>A refusal with a code.</summary>
    public static ManifestSignatureResult Failed(string errorCode) => new(false, null, null, errorCode);
}

/// <summary>
/// Signs an export bundle's <c>manifest.json</c> with the instance export key (doc 44 section 6.3, doc 76 section 6.3). The Identity
/// Service implements it over the same <c>export</c> key as <see cref="ISnapshotSigner"/>; the private key never leaves Identity. The
/// output is the raw form <c>manifest.sig</c> and <c>manifest.pub</c> carry, so the offline verifier needs no server.
/// </summary>
public interface IBundleManifestSigner
{
    /// <summary>True when a key is (or can be) used to sign. Called before any personal data is read, so a missing key refuses early.</summary>
    ValueTask<bool> IsAvailableAsync(CancellationToken ct);

    /// <summary>Signs the manifest bytes. Never returns a fake signature.</summary>
    ValueTask<ManifestSignatureResult> SignManifestAsync(ReadOnlyMemory<byte> manifest, CancellationToken ct);
}

/// <summary>The signer used when Identity has supplied none: it signs nothing (fail closed).</summary>
public sealed class NullBundleManifestSigner : IBundleManifestSigner
{
    /// <summary>The shared instance.</summary>
    public static NullBundleManifestSigner Instance { get; } = new();

    /// <inheritdoc />
    public ValueTask<bool> IsAvailableAsync(CancellationToken ct) => ValueTask.FromResult(false);

    /// <inheritdoc />
    public ValueTask<ManifestSignatureResult> SignManifestAsync(ReadOnlyMemory<byte> manifest, CancellationToken ct) =>
        ValueTask.FromResult(ManifestSignatureResult.Failed(NullSnapshotSigner.SignerUnavailable));
}
