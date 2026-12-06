using System.Text.Json;

namespace Bazaar.Server.Biometric.WebAuthn;

/// <summary>
/// The Bazaar claims in the signed client data of a biometric assertion (doc 48 section 8.1): the factor, the liveness result and the
/// client time. The standard WebAuthn members are parsed by the shared <c>Bazaar.WebAuthn.Parsing</c> library; this reads only the
/// <c>bazaar</c> object. A missing or mistyped member refuses.
/// </summary>
internal sealed record BazaarClaims(string FactorName, string LivenessName, long AtMilliseconds)
{
    public static bool TryParse(ReadOnlySpan<byte> json, out BazaarClaims? parsed)
    {
        parsed = null;
        try
        {
            var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 4, CommentHandling = JsonCommentHandling.Disallow });
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("bazaar", out var bazaar) || bazaar.ValueKind != JsonValueKind.Object
                || !TryString(bazaar, "factor", out var factor) || !TryString(bazaar, "liveness", out var liveness)
                || !bazaar.TryGetProperty("at", out var at) || at.ValueKind != JsonValueKind.Number || !at.TryGetInt64(out var atMs))
                return false;

            parsed = new BazaarClaims(factor, liveness, atMs);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryString(JsonElement element, string name, out string value)
    {
        value = string.Empty;
        if (!element.TryGetProperty(name, out var p) || p.ValueKind != JsonValueKind.String)
            return false;
        value = p.GetString() ?? string.Empty;
        return value.Length > 0;
    }
}
