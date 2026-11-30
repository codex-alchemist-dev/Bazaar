using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Bazaar.Server.StatusIncidents;

/// <summary>
/// Canonical JSON for signing (doc 77 section 7.6, RFC 8785 style): no whitespace, object members sorted by ordinal key order, integers
/// only for numbers (the schema has no fractional numbers), strings escaped minimally. Control characters other than the short escapes
/// are written with uppercase hex by .NET, which differs from RFC 8785; the linter forbids those characters, so the case does not arise.
/// </summary>
public static class CanonicalJson
{
    private static readonly JsonWriterOptions _options = new() { Indented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static byte[] Write(JsonNode? node)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, _options))
        {
            WriteNode(writer, node);
        }

        return stream.ToArray();
    }

    /// <summary>Parses JSON text and writes it back canonically.</summary>
    public static byte[] Canonicalise(ReadOnlySpan<byte> json) => Write(JsonNode.Parse(json));

    private static void WriteNode(Utf8JsonWriter writer, JsonNode? node)
    {
        switch (node)
        {
            case null:
                writer.WriteNullValue();
                break;
            case JsonObject obj:
                writer.WriteStartObject();
                foreach (var (key, value) in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(key);
                    WriteNode(writer, value);
                }

                writer.WriteEndObject();
                break;
            case JsonArray array:
                writer.WriteStartArray();
                foreach (var item in array)
                {
                    WriteNode(writer, item);
                }

                writer.WriteEndArray();
                break;
            case JsonValue value:
                if (value.TryGetValue<string>(out var text))
                {
                    writer.WriteStringValue(text);
                }
                else if (value.TryGetValue<bool>(out var flag))
                {
                    writer.WriteBooleanValue(flag);
                }
                else if (value.TryGetValue<long>(out var whole))
                {
                    writer.WriteNumberValue(whole);
                }
                else if (value.TryGetValue<int>(out var small))
                {
                    writer.WriteNumberValue(small);
                }
                else
                {
                    throw new InvalidOperationException("Canonical status JSON allows strings, booleans and integer numbers only.");
                }

                break;
            default:
                throw new InvalidOperationException("Unsupported JSON node.");
        }
    }
}
