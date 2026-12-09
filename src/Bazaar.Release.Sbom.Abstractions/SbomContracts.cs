namespace Bazaar.Release.Sbom;

/// <summary>One component of a release: a NuGet package or a bundled native part (doc 49 section 3).</summary>
/// <param name="Name">Package id or component name.</param>
/// <param name="Version">Component version.</param>
/// <param name="Purl">The package URL (<c>pkg:nuget/Name@Version</c> for NuGet).</param>
/// <param name="Sha512Base64">The content hash the restore recorded, when known.</param>
/// <param name="LicenceSpdx">The SPDX licence expression, or null when the package declares none.</param>
public sealed record SbomComponent(string Name, string Version, string Purl, string? Sha512Base64, string? LicenceSpdx);

/// <summary>What the SBOM describes: the release itself.</summary>
/// <param name="Name">The product name, for example <c>bazaar</c>.</param>
/// <param name="Version">The release SemVer.</param>
public sealed record SbomSubject(string Name, string Version);

/// <summary>A generated CycloneDX 1.6 JSON document.</summary>
/// <param name="Json">The UTF-8 JSON bytes. These exact bytes are hashed and signed.</param>
/// <param name="Sha256Hex">Lowercase hex SHA-256 of <paramref name="Json"/>.</param>
/// <param name="Components">The components the document lists.</param>
public sealed record SbomDocument(byte[] Json, string Sha256Hex, IReadOnlyList<SbomComponent> Components);

/// <summary>The SBOM could not be produced, or one that was supplied is not acceptable. A build that cannot produce its SBOM fails (doc 49 section 3).</summary>
public sealed class SbomException(string message) : Exception(message);

/// <summary>Reads the locked package graph of the build: every package that ships, with its version, hash and licence.</summary>
public interface IPackageGraphSource
{
    /// <summary>Returns the components. Throws <see cref="SbomException"/> when the graph cannot be read or is empty.</summary>
    ValueTask<IReadOnlyList<SbomComponent>> ReadAsync(CancellationToken cancellationToken = default);
}

/// <summary>Produces the CycloneDX 1.6 JSON SBOM for a release.</summary>
public interface ISbomGenerator
{
    /// <summary>Generates the SBOM. Throws <see cref="SbomException"/> when it cannot, so the release fails.</summary>
    ValueTask<SbomDocument> GenerateAsync(SbomSubject subject, CancellationToken cancellationToken = default);
}

/// <summary>The outcome of checking a CycloneDX document.</summary>
/// <param name="Valid">True when the document is CycloneDX 1.6 JSON with at least one component.</param>
/// <param name="Reason">A fixed reason word when invalid, otherwise null.</param>
/// <param name="Components">The components read from the document; empty when invalid.</param>
public sealed record SbomValidation(bool Valid, string? Reason, IReadOnlyList<SbomComponent> Components);

/// <summary>Checks a CycloneDX document's shape. It never trusts the producer.</summary>
public interface ISbomValidator
{
    /// <summary>Validates the bytes.</summary>
    SbomValidation Validate(ReadOnlySpan<byte> json);
}

/// <summary>How serious an advisory is.</summary>
public enum AdvisorySeverity
{
    /// <summary>Not rated.</summary>
    Unknown = 0,

    /// <summary>Low.</summary>
    Low = 1,

    /// <summary>Medium.</summary>
    Medium = 2,

    /// <summary>High.</summary>
    High = 3,

    /// <summary>Critical. Blocks promotion past canary.</summary>
    Critical = 4,
}

/// <summary>A known vulnerability that affects one component.</summary>
/// <param name="Id">The advisory id (a CVE or GHSA id).</param>
/// <param name="Severity">The severity.</param>
/// <param name="PackageName">The affected component.</param>
/// <param name="PackageVersion">The affected component version.</param>
/// <param name="Summary">One line of text.</param>
public sealed record Advisory(string Id, AdvisorySeverity Severity, string PackageName, string PackageVersion, string Summary);

/// <summary>The advisory feed. An implementation owns its endpoint and cache; the operator can point it at a mirror.</summary>
public interface IAdvisorySource
{
    /// <summary>Returns the advisories that affect these components. Throws when the feed cannot be reached: an unreachable feed is never "clean".</summary>
    ValueTask<IReadOnlyList<Advisory>> FindAsync(IReadOnlyList<SbomComponent> components, CancellationToken cancellationToken = default);
}

/// <summary>A component whose licence the operator's policy does not allow.</summary>
/// <param name="Component">The component name and version.</param>
/// <param name="Licence">The licence found, or <c>none</c>.</param>
/// <param name="Reason">The fixed reason word: <c>denied</c> or <c>undeclared</c>.</param>
public sealed record LicenceFinding(string Component, string Licence, string Reason);

/// <summary>The result of a scan.</summary>
/// <param name="Advisories">Every advisory that affects the SBOM.</param>
/// <param name="LicenceFindings">Every component the licence policy flags.</param>
public sealed record SbomScanResult(IReadOnlyList<Advisory> Advisories, IReadOnlyList<LicenceFinding> LicenceFindings)
{
    /// <summary>The advisories of critical severity.</summary>
    public IEnumerable<Advisory> Critical => Advisories.Where(a => a.Severity == AdvisorySeverity.Critical);
}

/// <summary>Scans an SBOM for vulnerabilities and licence problems.</summary>
public interface ISbomScanner
{
    /// <summary>Scans. Throws when the advisory feed fails.</summary>
    ValueTask<SbomScanResult> ScanAsync(IReadOnlyList<SbomComponent> components, CancellationToken cancellationToken = default);
}

/// <summary>An archive the SBOM is bound to.</summary>
/// <param name="Name">The archive file name.</param>
/// <param name="Sha256Hex">Lowercase hex SHA-256 of the archive.</param>
public sealed record SbomArchive(string Name, string Sha256Hex);

/// <summary>
/// The signed statement for one release. The signature covers the SBOM and the archives together (doc 49 section 3: "the signature covers
/// the artifact and its SBOM"), so neither can be swapped on its own.
/// </summary>
/// <param name="Version">The release SemVer.</param>
/// <param name="SbomSha256">Lowercase hex SHA-256 of the SBOM bytes.</param>
/// <param name="Archives">The archives, sorted by name.</param>
/// <param name="KeyFingerprint">Lowercase hex SHA-256 of the signing public key.</param>
/// <param name="Signature">Base64 signature envelope (doc 76 section 6.3 form) over <see cref="SbomAttestation.BoundDigest"/>.</param>
public sealed record SbomAttestation(string Version, string SbomSha256, IReadOnlyList<SbomArchive> Archives, string KeyFingerprint, string Signature)
{
    /// <summary>The file name of the SBOM in the feed's <c>sbom</c> folder.</summary>
    public static string SbomFileName(string version) => $"bazaar-{version}.cdx.json";

    /// <summary>The file name of the attestation in the feed's <c>sbom</c> folder.</summary>
    public static string AttestationFileName(string version) => $"bazaar-{version}.sbom-attestation.json";

    /// <summary>
    /// The digest that is signed: SHA-256 over a fixed text that names the version, the SBOM digest and each archive. The text is
    /// line based and sorted, so the same inputs always give the same digest.
    /// </summary>
    public static byte[] BoundDigest(string version, string sbomSha256, IEnumerable<SbomArchive> archives)
    {
        var lines = new List<string> { "bazaar-sbom-attestation-v1", "version " + version, "sbom " + sbomSha256 };
        lines.AddRange(archives.OrderBy(a => a.Name, StringComparer.Ordinal).Select(a => $"archive {a.Name} {a.Sha256Hex}"));
        return System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join('\n', lines) + "\n"));
    }
}

/// <summary>The SBOM and its attestation, as the feed serves them.</summary>
/// <param name="SbomJson">The SBOM bytes.</param>
/// <param name="Attestation">The signed statement.</param>
public sealed record SignedSbom(byte[] SbomJson, SbomAttestation Attestation);

/// <summary>Generates, scans and signs the SBOM of a release at publish time.</summary>
public interface IReleaseSbomAttester
{
    /// <summary>
    /// Generates the SBOM, validates it, and signs it together with the archives. Throws <see cref="SbomException"/> when any step fails
    /// (no SBOM, an invalid SBOM, or a refused signature), so the publish stops.
    /// </summary>
    ValueTask<SignedSbom> AttestAsync(string version, IReadOnlyList<SbomArchive> archives, CancellationToken cancellationToken = default);
}

/// <summary>Where signed SBOMs are kept, one per release version.</summary>
public interface ISignedSbomStore
{
    /// <summary>Saves the pair. A later save for the same version replaces it.</summary>
    ValueTask SaveAsync(SignedSbom sbom, CancellationToken cancellationToken = default);

    /// <summary>Returns the stored pair for a version, or null.</summary>
    ValueTask<SignedSbom?> GetAsync(string version, CancellationToken cancellationToken = default);
}

/// <summary>Checks one signature envelope. The client holds a pinned public key; nothing here holds a private key.</summary>
public interface ISbomSignatureChecker
{
    /// <summary>True when <paramref name="envelope"/> is a valid signature over <paramref name="digest"/> by the pinned key.</summary>
    bool Verify(ReadOnlySpan<byte> digest, ReadOnlySpan<byte> envelope);

    /// <summary>Lowercase hex SHA-256 of the pinned public key; compared with the attestation's fingerprint.</summary>
    string KeyFingerprint { get; }
}

/// <summary>The outcome of verifying a signed SBOM.</summary>
/// <param name="Verified">True when the SBOM, the archives and the signature all agree.</param>
/// <param name="Reason">A fixed reason word when not verified: <c>ok</c>, <c>sbom_hash_mismatch</c>, <c>sbom_invalid</c>, <c>archive_missing</c>, <c>archive_hash_mismatch</c>, <c>wrong_key</c>, <c>bad_signature</c> or <c>version_mismatch</c>.</param>
public sealed record SbomVerification(bool Verified, string Reason);

/// <summary>Verifies a signed SBOM on install and on update (doc 49 section 3).</summary>
public interface ISbomVerifier
{
    /// <summary>Verifies the SBOM and attestation against the archives actually downloaded.</summary>
    SbomVerification Verify(string version, ReadOnlySpan<byte> sbomJson, SbomAttestation attestation, IReadOnlyList<SbomArchive> downloadedArchives);
}

/// <summary>The decision of the promotion gate.</summary>
/// <param name="Allowed">True when the build may move to the next ring.</param>
/// <param name="Reason">A fixed reason word: <c>no_gate_needed</c>, <c>clean</c>, <c>no_sbom</c>, <c>critical_vulnerability</c>, <c>licence_denied</c> or <c>scan_unavailable</c>.</param>
/// <param name="Findings">The advisory and licence ids that blocked it; empty when allowed.</param>
public sealed record PromotionVerdict(bool Allowed, string Reason, IReadOnlyList<string> Findings);

/// <summary>Blocks a build from leaving the canary ring while its SBOM shows a known critical vulnerability (doc 49 section 3).</summary>
public interface IReleasePromotionGate
{
    /// <summary>Checks a build that is about to leave <paramref name="ring"/> (<c>canary</c>, <c>early</c> or <c>broad</c>).</summary>
    ValueTask<PromotionVerdict> CheckAsync(string version, string ring, CancellationToken cancellationToken = default);
}
