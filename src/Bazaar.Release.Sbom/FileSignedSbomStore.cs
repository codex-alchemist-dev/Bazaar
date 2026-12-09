using System.Text.Json;

namespace Bazaar.Release.Sbom;

/// <summary>Keeps each release's SBOM and attestation in the feed's <c>sbom</c> folder, written by atomic rename.</summary>
public sealed class FileSignedSbomStore(string feedRoot) : ISignedSbomStore
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>The folder the files live in.</summary>
    public string Directory { get; } = Path.Combine(Path.GetFullPath(feedRoot), "sbom");

    /// <inheritdoc />
    public async ValueTask SaveAsync(SignedSbom sbom, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sbom);
        RequireSafe(sbom.Attestation.Version);
        System.IO.Directory.CreateDirectory(Directory);
        await WriteAsync(SbomAttestation.SbomFileName(sbom.Attestation.Version), sbom.SbomJson, cancellationToken).ConfigureAwait(false);
        await WriteAsync(SbomAttestation.AttestationFileName(sbom.Attestation.Version), JsonSerializer.SerializeToUtf8Bytes(sbom.Attestation, _json), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<SignedSbom?> GetAsync(string version, CancellationToken cancellationToken = default)
    {
        RequireSafe(version);
        var sbom = Path.Combine(Directory, SbomAttestation.SbomFileName(version));
        var attestation = Path.Combine(Directory, SbomAttestation.AttestationFileName(version));
        if (!File.Exists(sbom) || !File.Exists(attestation))
        {
            return null;
        }

        try
        {
            var statement = JsonSerializer.Deserialize<SbomAttestation>(await File.ReadAllBytesAsync(attestation, cancellationToken).ConfigureAwait(false), _json);
            return statement is null ? null : new SignedSbom(await File.ReadAllBytesAsync(sbom, cancellationToken).ConfigureAwait(false), statement);
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            return null;
        }
    }

    private async Task WriteAsync(string name, byte[] bytes, CancellationToken cancellationToken)
    {
        var path = Path.Combine(Directory, name);
        await File.WriteAllBytesAsync(path + ".tmp", bytes, cancellationToken).ConfigureAwait(false);
        File.Move(path + ".tmp", path, overwrite: true);
    }

    private static void RequireSafe(string version)
    {
        if (string.IsNullOrEmpty(version) || version.Length > 100 || version.Contains("..", StringComparison.Ordinal)
            || !version.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '+'))
        {
            throw new ArgumentException("not a safe release version", nameof(version));
        }
    }
}
