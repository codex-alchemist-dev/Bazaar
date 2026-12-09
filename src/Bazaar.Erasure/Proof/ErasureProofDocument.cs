using System.Text.Json;

namespace Bazaar.Erasure;

/// <summary>
/// The audit payload of an <c>erasure.proof</c> row (doc 48 section 9): the proof fields and the signature, as JSON. It holds the
/// salted subject reference and never the person id, key material or any personal value. <see cref="Kind"/> is the audit row kind.
/// </summary>
public static class ErasureProofDocument
{
    /// <summary>The audit kind of a proof row.</summary>
    public const string Kind = "erasure.proof";

    /// <summary>Writes the proof and its signature as a JSON document (byte arrays as base64, times as UTC ticks and ISO text).</summary>
    public static string Write(ErasureProof proof, byte[] signature)
    {
        ArgumentNullException.ThrowIfNull(proof);
        ArgumentNullException.ThrowIfNull(signature);
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("domain", ErasureProof.SignedDomain);
            w.WriteString("subjectRef", Convert.ToBase64String(proof.SubjectRef));
            w.WriteStartArray("keyIds");
            foreach (var k in proof.KeyIds)
                w.WriteStringValue(k);
            w.WriteEndArray();
            w.WriteStartArray("scopes");
            foreach (var s in proof.Scopes)
                w.WriteStringValue(s);
            w.WriteEndArray();
            w.WriteString("backupExpiry", proof.BackupExpiry.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            w.WriteString("erasedAt", proof.ErasedAt.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            w.WriteString("signingKeyId", proof.SigningKeyId);
            w.WriteString("signature", Convert.ToBase64String(signature));
            w.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Parses a payload written by <see cref="Write"/>. Returns false for anything malformed; never throws on bad input.</summary>
    public static bool TryRead(string json, out ErasureProof? proof, out byte[]? signature)
    {
        proof = null;
        signature = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || root.GetProperty("domain").GetString() != ErasureProof.SignedDomain)
            {
                return false;
            }

            var keyIds = root.GetProperty("keyIds").EnumerateArray().Select(e => e.GetString()!).ToArray();
            var scopes = root.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()!).ToArray();
            var parsed = ErasureProof.Create(
                Convert.FromBase64String(root.GetProperty("subjectRef").GetString()!),
                keyIds,
                scopes,
                ParseUtc(root.GetProperty("backupExpiry").GetString()!),
                ParseUtc(root.GetProperty("erasedAt").GetString()!),
                root.GetProperty("signingKeyId").GetString()!);
            signature = Convert.FromBase64String(root.GetProperty("signature").GetString()!);
            proof = parsed;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
        {
            return false;
        }
    }

    private static DateTimeOffset ParseUtc(string text) =>
        new(DateTime.Parse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime(), TimeSpan.Zero);
}
