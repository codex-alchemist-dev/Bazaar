using System.Text.Json;

namespace Bazaar.Release.Sbom;

/// <summary>Checks that a document is CycloneDX 1.6 JSON with at least one well-formed component. Never throws for bad input.</summary>
public sealed class SbomValidator : ISbomValidator
{
    private static readonly SbomValidation _empty = new(false, "", []);

    /// <inheritdoc />
    public SbomValidation Validate(ReadOnlySpan<byte> json)
    {
        if (json.Length == 0)
        {
            return Bad("empty");
        }

        try
        {
            using var doc = JsonDocument.Parse(json.ToArray());
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Str(root, "bomFormat") != "CycloneDX")
            {
                return Bad("not_cyclonedx");
            }

            if (Str(root, "specVersion") != "1.6")
            {
                return Bad("wrong_spec_version");
            }

            if (!root.TryGetProperty("components", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
            {
                return Bad("no_components");
            }

            var components = new List<SbomComponent>();
            foreach (var c in list.EnumerateArray())
            {
                var name = Str(c, "name");
                var version = Str(c, "version");
                var purl = Str(c, "purl");
                if (c.ValueKind != JsonValueKind.Object || string.IsNullOrEmpty(name) || string.IsNullOrEmpty(version) || string.IsNullOrEmpty(purl))
                {
                    return Bad("bad_component");
                }

                string? hash = null;
                if (c.TryGetProperty("hashes", out var hashes) && hashes.ValueKind == JsonValueKind.Array)
                {
                    foreach (var h in hashes.EnumerateArray())
                    {
                        if (Str(h, "alg") == "SHA-512" && Str(h, "content") is { Length: > 0 } hex)
                        {
                            hash = Convert.ToBase64String(Convert.FromHexString(hex));
                        }
                    }
                }

                string? licence = null;
                if (c.TryGetProperty("licenses", out var licences) && licences.ValueKind == JsonValueKind.Array && licences.GetArrayLength() > 0)
                {
                    licence = Str(licences[0], "expression");
                }

                components.Add(new SbomComponent(name, version, purl, hash, licence));
            }

            return new SbomValidation(true, null, components);
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException)
        {
            return Bad("not_json");
        }
    }

    private static SbomValidation Bad(string reason) => _empty with { Reason = reason };

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
