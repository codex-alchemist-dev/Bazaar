using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bazaar.Contracts.Releases;
using Bazaar.Release.Sbom;

namespace Bazaar.Client.Updater.Linux;

/// <summary>
/// The verification path for a build that pins an ECDSA P-256 company update key (PEM, doc 37 section 4e and doc 49 section 3.3, PROPOSED),
/// used instead of gpg. It checks that the key file is the pinned key, that the archive's signature envelope (doc 76 section 6.3 form) is
/// valid over the archive's SHA-256, and then that the release's signed SBOM and attestation verify against the same key and the package
/// that was downloaded. Any miss stops the install before anything is extracted. A build that pins an OpenPGP key never comes here.
/// </summary>
internal sealed class PinnedKeyFeedVerifier
{
    private const int _maxSbomBytes = 16 * 1024 * 1024;
    private const int _maxAttestationBytes = 256 * 1024;

    private readonly LinuxUpdaterSettings _settings;
    private readonly IUpdateFileSystem _fs;
    private readonly EcdsaP256EnvelopeChecker _checker;

    private PinnedKeyFeedVerifier(LinuxUpdaterSettings settings, IUpdateFileSystem fs, EcdsaP256EnvelopeChecker checker)
    {
        _settings = settings;
        _fs = fs;
        _checker = checker;
    }

    /// <summary>The PEM header of an ECDSA SubjectPublicKeyInfo, the form this path takes.</summary>
    internal const string SpkiPemHeader = "-----BEGIN PUBLIC KEY-----";

    /// <summary>Loads the pinned key when the key file is an ECDSA PEM. Returns null for anything else (the gpg path), or when the key file cannot be read.</summary>
    internal static PinnedKeyFeedVerifier? TryCreate(LinuxUpdaterSettings settings, IUpdateFileSystem fs, out UpdateFailure? failure)
    {
        failure = null;
        if (!fs.FileExists(settings.PinnedKeyPath))
        {
            return null;
        }

        string text;
        try
        {
            using var stream = fs.OpenRead(settings.PinnedKeyPath);
            using var reader = new StreamReader(stream, Encoding.UTF8, true, 4096, false);
            var buffer = new char[64 * 1024];
            text = new string(buffer, 0, reader.ReadBlock(buffer, 0, buffer.Length));
        }
        catch (IOException)
        {
            return null;
        }

        if (!text.TrimStart().StartsWith(SpkiPemHeader, StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            using var key = ECDsa.Create();
            key.ImportFromPem(text);
            if (key.KeySize != 256)
            {
                failure = new UpdateFailure(UpdateStatus.FingerprintMismatch, "The pinned key is not an ECDSA P-256 key.");
                return null;
            }

            var checker = new EcdsaP256EnvelopeChecker(key.ExportSubjectPublicKeyInfo());
            if (!string.Equals(checker.KeyFingerprint, settings.PinnedKeyFingerprint, StringComparison.Ordinal))
            {
                failure = new UpdateFailure(UpdateStatus.FingerprintMismatch, "The key file is not the pinned key.");
                return null;
            }

            return new PinnedKeyFeedVerifier(settings, fs, checker);
        }
        catch (Exception e) when (e is CryptographicException or ArgumentException)
        {
            failure = new UpdateFailure(UpdateStatus.FingerprintMismatch, "The pinned key file cannot be read as an ECDSA key.");
            return null;
        }
    }

    /// <summary>Checks the archive's signature file. Returns null when it is good.</summary>
    internal async Task<UpdateFailure?> VerifyArchiveAsync(string tarball, string signatureFile, CancellationToken ct)
    {
        byte[] digest;
        await using (var stream = _fs.OpenRead(tarball))
        {
            digest = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        }

        byte[] envelope;
        try
        {
            envelope = Convert.FromBase64String((await ReadAsync(signatureFile, 64 * 1024, ct).ConfigureAwait(false)).Trim());
        }
        catch (Exception e) when (e is FormatException or IOException)
        {
            return new UpdateFailure(UpdateStatus.SignatureInvalid, "The signature file is not a signature.");
        }

        return _checker.Verify(digest, envelope) ? null : new UpdateFailure(UpdateStatus.SignatureInvalid, "The package signature does not verify against the pinned key.");
    }

    /// <summary>
    /// Fetches and checks the release's SBOM and attestation. With <see cref="LinuxUpdaterSettings.RequireSbom"/> off a release with no SBOM at all
    /// passes; one that has an SBOM which does not verify never does.
    /// </summary>
    internal async Task<UpdateFailure?> VerifySbomAsync(
        ReleaseManifest manifest, ReleaseArtifact artifact, Func<string, string, long, Task<UpdateFailure?>> download, string work, CancellationToken ct)
    {
        string sbomFile = UnixPath.Combine(work, "release.cdx.json");
        string attestationFile = UnixPath.Combine(work, "release.sbom-attestation.json");
        var missing = await download("sbom/" + SbomAttestation.SbomFileName(manifest.AppVersion), sbomFile, _maxSbomBytes).ConfigureAwait(false)
            ?? await download("sbom/" + SbomAttestation.AttestationFileName(manifest.AppVersion), attestationFile, _maxAttestationBytes).ConfigureAwait(false);
        if (missing is not null)
        {
            return _settings.RequireSbom ? new UpdateFailure(UpdateStatus.SbomRejected, "The release has no signed SBOM: " + missing.Detail) : null;
        }

        try
        {
            // The SBOM bytes are hashed as served, so they are read as raw bytes, not through text.
            byte[] sbom;
            await using (var raw = _fs.OpenRead(sbomFile))
            using (var copy = new MemoryStream())
            {
                await raw.CopyToAsync(copy, ct).ConfigureAwait(false);
                sbom = copy.ToArray();
            }

            var attestation = ParseAttestation(await ReadAsync(attestationFile, _maxAttestationBytes, ct).ConfigureAwait(false));
            string archiveName = artifact.Url[(artifact.Url.LastIndexOf('/') + 1)..];
            var result = new SbomVerifier(_checker, new SbomValidator()).Verify(manifest.AppVersion, sbom, attestation, [new SbomArchive(archiveName, artifact.Sha256)]);
            return result.Verified ? null : new UpdateFailure(UpdateStatus.SbomRejected, "The signed SBOM was refused: " + result.Reason);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or IOException)
        {
            return new UpdateFailure(UpdateStatus.SbomRejected, "The signed SBOM could not be read: " + e.Message);
        }
    }

    private static SbomAttestation ParseAttestation(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var archives = root.GetProperty("archives").EnumerateArray()
            .Select(a => new SbomArchive(a.GetProperty("name").GetString() ?? "", a.GetProperty("sha256Hex").GetString() ?? "")).ToArray();
        return new SbomAttestation(
            root.GetProperty("version").GetString() ?? "",
            root.GetProperty("sbomSha256").GetString() ?? "",
            archives,
            root.GetProperty("keyFingerprint").GetString() ?? "",
            root.GetProperty("signature").GetString() ?? "");
    }

    private async Task<string> ReadAsync(string path, int max, CancellationToken ct)
    {
        await using var stream = _fs.OpenRead(path);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var text = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        return text.Length > max ? throw new IOException("a file is larger than its limit") : text;
    }
}
