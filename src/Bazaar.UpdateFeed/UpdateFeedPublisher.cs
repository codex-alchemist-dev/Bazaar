using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Bazaar.Contracts.Releases;
using Bazaar.Contracts.Wire;

namespace Bazaar.UpdateFeed;

/// <summary>
/// Publishes a complete client build set (doc 37 section 4e): one archive per desktop target (<c>zip</c> for Windows, <c>tar.gz</c> for
/// Linux), the SHA-256 of each, a signature over that digest, then one manifest per OS written last by an atomic rename so a client never
/// sees a manifest whose files are missing. A set marked <c>INCOMPLETE</c> is refused, and any failure leaves the previous feed untouched.
/// </summary>
public sealed class UpdateFeedPublisher(UpdateFeedLayout layout, IUpdateFeedSigner signer, string minProtocol, string maxProtocol, string schemaVersion) : IUpdateFeedPublisher
{
    /// <summary>The marker the company build module leaves in an incomplete set.</summary>
    public const string IncompleteMarker = "INCOMPLETE";

    /// <inheritdoc />
    public async Task<UpdateFeedPublishResult> PublishAsync(UpdateFeedPublishRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            if (!Directory.Exists(request.SetDirectory))
            {
                return new UpdateFeedPublishResult(false, "the client build set folder does not exist");
            }

            if (File.Exists(Path.Combine(request.SetDirectory, IncompleteMarker)))
            {
                return new UpdateFeedPublishResult(false, "the client build set is incomplete and is not published");
            }

            Directory.CreateDirectory(layout.FilesDirectory);
            var byOs = new Dictionary<string, List<ReleaseArtifact>>(StringComparer.Ordinal);
            string? fingerprint = null;
            foreach (var targetDir in Directory.GetDirectories(request.SetDirectory).OrderBy(d => d, StringComparer.Ordinal))
            {
                var target = Path.GetFileName(targetDir);
                if (!TryClassify(target, out var os, out var arch, out var format))
                {
                    continue;
                }

                var name = $"bazaar-{request.Version}-{target}.{format}";
                var archive = Path.Combine(layout.FilesDirectory, name);
                Archive(targetDir, archive, format);
                var digest = await HashAsync(archive, ct).ConfigureAwait(false);
                var signed = await signer.SignAsync(digest, ct).ConfigureAwait(false);
                fingerprint ??= signed.KeyFingerprint;
                if (fingerprint != signed.KeyFingerprint)
                {
                    return new UpdateFeedPublishResult(false, "the signing key changed during the publish");
                }

                var hex = Convert.ToHexStringLower(digest);
                var size = new FileInfo(archive).Length;
                var sig = Convert.ToBase64String(signed.Envelope);
                ReleaseArtifact artifact;
                if (os == ReleaseArtifact.OsLinux)
                {
                    await File.WriteAllTextAsync(archive + ".sha256", $"{hex}  {name}\n", ct).ConfigureAwait(false);
                    await File.WriteAllTextAsync(archive + ".sig", sig, ct).ConfigureAwait(false);
                    artifact = new ReleaseArtifact(os, arch, format, "files/" + name, size, hex, "files/" + name + ".sha256", "files/" + name + ".sig");
                }
                else
                {
                    artifact = new ReleaseArtifact(os, arch, format, "files/" + name, size, hex, null, null, sig);
                }

                if (!byOs.TryGetValue(os, out var list))
                {
                    byOs[os] = list = [];
                }

                list.Add(artifact);
            }

            if (byOs.Count == 0 || fingerprint is null)
            {
                return new UpdateFeedPublishResult(false, "the build set has no desktop target to publish");
            }

            foreach (var (os, artifacts) in byOs)
            {
                var manifest = new ReleaseManifest(request.Channel, request.Version, minProtocol, maxProtocol, schemaVersion, fingerprint, artifacts);
                var json = JsonSerializer.SerializeToUtf8Bytes(manifest, WireJsonContext.Default.ReleaseManifest);
                var path = layout.ManifestPath(os);
                var temp = path + ".tmp";
                await File.WriteAllBytesAsync(temp, json, ct).ConfigureAwait(false);
                File.Move(temp, path, overwrite: true);
            }

            RemoveUnreferencedFiles();
            return new UpdateFeedPublishResult(true, $"published {request.Version} for {string.Join(", ", byOs.Keys.Order(StringComparer.Ordinal))}");
        }
        catch (Exception e) when (e is UpdateFeedSigningException or IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            return new UpdateFeedPublishResult(false, e.Message);
        }
    }

    private static bool TryClassify(string target, out string os, out string arch, out string format)
    {
        (os, arch, format) = target switch
        {
            "windows-x64" => (ReleaseArtifact.OsWindows, ReleaseArtifact.ArchWindowsX64, ReleaseArtifact.FormatZip),
            "windows-arm64" => (ReleaseArtifact.OsWindows, ReleaseArtifact.ArchWindowsArm64, ReleaseArtifact.FormatZip),
            "linux-x64" => (ReleaseArtifact.OsLinux, ReleaseArtifact.ArchLinuxX64, ReleaseArtifact.FormatTarGz),
            "linux-arm64" => (ReleaseArtifact.OsLinux, ReleaseArtifact.ArchLinuxArm64, ReleaseArtifact.FormatTarGz),
            _ => (string.Empty, string.Empty, string.Empty),
        };
        return os.Length > 0;
    }

    private static void Archive(string sourceDirectory, string archivePath, string format)
    {
        File.Delete(archivePath);
        if (format == ReleaseArtifact.FormatZip)
        {
            ZipFile.CreateFromDirectory(sourceDirectory, archivePath, CompressionLevel.Optimal, includeBaseDirectory: false);
            return;
        }

        using var file = File.Create(archivePath);
        using var gzip = new GZipStream(file, CompressionLevel.Optimal);
        TarFile.CreateFromDirectory(sourceDirectory, gzip, includeBaseDirectory: false);
    }

    private static async Task<byte[]> HashAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        return await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
    }

    private void RemoveUnreferencedFiles()
    {
        var referenced = new HashSet<string>(StringComparer.Ordinal);
        foreach (var manifest in Directory.GetFiles(layout.Root, "manifest-*.json"))
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(manifest));
            foreach (var artifact in doc.RootElement.GetProperty("artifacts").EnumerateArray())
            {
                foreach (var key in new[] { "url", "sha256Url", "signatureUrl" })
                {
                    if (artifact.TryGetProperty(key, out var value) && value.GetString() is { } url)
                    {
                        referenced.Add(Path.GetFileName(url));
                    }
                }
            }
        }

        foreach (var file in Directory.GetFiles(layout.FilesDirectory))
        {
            if (!referenced.Contains(Path.GetFileName(file)))
            {
                File.Delete(file);
            }
        }
    }
}
