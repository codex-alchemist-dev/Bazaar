using System.Text.Json;
using Bazaar.Release.Sbom;
using Bazaar.Updates;

namespace Bazaar.Client.Updates;

/// <summary>Checks a release's signed SBOM before the updater marks a download ready. Returns null when it passes, otherwise a fixed reason word.</summary>
public interface IClientSbomCheck
{
    /// <summary>Verifies the SBOM of <paramref name="version"/> against the package that was downloaded.</summary>
    Task<string?> VerifyAsync(string version, string packageName, string packageSha256, CancellationToken ct);
}

/// <summary>
/// The Windows head's SBOM check (doc 49 section 3.3, PROPOSED): fetches the release's SBOM and attestation from the company feed and verifies
/// them with <see cref="SbomVerifier"/> against the pinned key and the downloaded package. With <paramref name="requireSbom"/> off a release
/// that has no SBOM at all passes; one whose SBOM does not verify never does.
/// </summary>
public sealed class PinnedKeySbomCheck(UpdateFeedClient feed, ISbomSignatureChecker checker, bool requireSbom = true) : IClientSbomCheck
{
    /// <inheritdoc />
    public async Task<string?> VerifyAsync(string version, string packageName, string packageSha256, CancellationToken ct)
    {
        (byte[] Sbom, byte[] Attestation)? files;
        try
        {
            files = await feed.GetSignedSbomAsync(version, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or InvalidDataException or IOException)
        {
            return "sbom_unreadable";
        }

        if (files is null)
        {
            return requireSbom ? "sbom_missing" : null;
        }

        try
        {
            using var doc = JsonDocument.Parse(files.Value.Attestation);
            var root = doc.RootElement;
            var attestation = new SbomAttestation(
                root.GetProperty("version").GetString() ?? "",
                root.GetProperty("sbomSha256").GetString() ?? "",
                [.. root.GetProperty("archives").EnumerateArray().Select(a => new SbomArchive(a.GetProperty("name").GetString() ?? "", a.GetProperty("sha256Hex").GetString() ?? ""))],
                root.GetProperty("keyFingerprint").GetString() ?? "",
                root.GetProperty("signature").GetString() ?? "");
            var result = new SbomVerifier(checker, new SbomValidator()).Verify(version, files.Value.Sbom, attestation, [new SbomArchive(packageName, packageSha256)]);
            return result.Verified ? null : result.Reason;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return "sbom_invalid";
        }
    }
}
