using System.Security.Cryptography;
using System.Text.Json;

namespace Bazaar.Release.Sbom;

/// <summary>
/// Writes a CycloneDX 1.6 JSON SBOM from the locked package graph (doc 49 section 3). Components are sorted and the document carries no
/// timestamp or random serial, so the same graph gives the same bytes: the signature then covers a stable file. The licence is an SPDX
/// expression and the hash is the content hash the restore recorded.
/// </summary>
public sealed class CycloneDxGenerator(IPackageGraphSource graph, ISbomValidator validator) : ISbomGenerator
{
    /// <inheritdoc />
    public async ValueTask<SbomDocument> GenerateAsync(SbomSubject subject, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        if (string.IsNullOrWhiteSpace(subject.Name) || string.IsNullOrWhiteSpace(subject.Version))
        {
            throw new SbomException("the SBOM subject needs a name and a version");
        }

        var components = (await graph.ReadAsync(cancellationToken).ConfigureAwait(false))
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Version, StringComparer.Ordinal).ToArray();
        if (components.Length == 0)
        {
            throw new SbomException("the package graph is empty, so no SBOM can be produced");
        }

        var root = $"pkg:generic/{Uri.EscapeDataString(subject.Name)}@{Uri.EscapeDataString(subject.Version)}";
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("bomFormat", "CycloneDX");
            w.WriteString("specVersion", "1.6");
            w.WriteNumber("version", 1);
            w.WriteStartObject("metadata");
            w.WriteStartObject("component");
            w.WriteString("type", "application");
            w.WriteString("bom-ref", root);
            w.WriteString("name", subject.Name);
            w.WriteString("version", subject.Version);
            w.WriteEndObject();
            w.WriteEndObject();
            w.WriteStartArray("components");
            foreach (var c in components)
            {
                w.WriteStartObject();
                w.WriteString("type", "library");
                w.WriteString("bom-ref", c.Purl);
                w.WriteString("name", c.Name);
                w.WriteString("version", c.Version);
                w.WriteString("purl", c.Purl);
                if (c.Sha512Base64 is { Length: > 0 } hash)
                {
                    w.WriteStartArray("hashes");
                    w.WriteStartObject();
                    w.WriteString("alg", "SHA-512");
                    w.WriteString("content", Convert.ToHexStringLower(Convert.FromBase64String(hash)));
                    w.WriteEndObject();
                    w.WriteEndArray();
                }

                if (c.LicenceSpdx is { Length: > 0 } licence)
                {
                    w.WriteStartArray("licenses");
                    w.WriteStartObject();
                    w.WriteString("expression", licence);
                    w.WriteEndObject();
                    w.WriteEndArray();
                }

                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        var json = buffer.ToArray();
        var check = validator.Validate(json);
        if (!check.Valid)
        {
            throw new SbomException("the generated SBOM failed its own check: " + check.Reason);
        }

        return new SbomDocument(json, Convert.ToHexStringLower(SHA256.HashData(json)), check.Components);
    }
}
