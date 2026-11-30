using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cdax.Kodo.Runtime;

namespace Bazaar.Kodo.Sentinel;

/// <summary>
/// The operator's edit of the trusted keys file (BAZAAR-COMPONENTS section 3, PROPOSED). It adds or replaces one key id and keeps every other
/// key. It never removes a key and never creates one; the key it adds must match a fingerprint the operator typed.
/// </summary>
public static class TrustedKeysFile
{
    /// <summary>Adds or replaces <paramref name="keyId"/>. Returns null on success, else the reason nothing was written.</summary>
    public static string? AddOrReplace(string path, string keyId, byte[] subjectPublicKeyInfo, string expectedFingerprint, DateTimeOffset notBefore, DateTimeOffset notAfter)
    {
        if (string.IsNullOrWhiteSpace(keyId))
        {
            return "a key id is required";
        }

        if (notAfter <= notBefore)
        {
            return "the validity window is empty";
        }

        if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(subjectPublicKeyInfo)), expectedFingerprint?.Trim().ToLowerInvariant(), StringComparison.Ordinal))
        {
            return "the key's fingerprint does not match the one you typed";
        }

        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(subjectPublicKeyInfo, out _);
            if (ecdsa.KeySize != 256)
            {
                return "the key is not a P-256 key";
            }
        }
        catch (CryptographicException)
        {
            return "the key is not a SubjectPublicKeyInfo";
        }

        JsonArray keys;
        try
        {
            keys = File.Exists(path)
                ? ((JsonNode.Parse(File.ReadAllBytes(path)) as JsonObject)?["keys"] as JsonArray ?? throw new InvalidDataException("no 'keys' list")).DeepClone() as JsonArray ?? []
                : [];
        }
        catch (Exception e) when (e is JsonException or InvalidDataException)
        {
            return "the existing trusted keys file is malformed; fix it by hand first";
        }

        var entry = new JsonObject
        {
            ["keyId"] = keyId,
            ["algorithm"] = EcdsaP256Sha256Verifier.AlgorithmName,
            ["publicKey"] = Convert.ToBase64String(subjectPublicKeyInfo),
            ["notBefore"] = notBefore.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            ["notAfter"] = notAfter.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        };
        var existing = keys.Select((k, i) => (k, i)).FirstOrDefault(t => t.k?["keyId"]?.GetValue<string>() == keyId);
        if (existing.k is not null)
        {
            keys[existing.i] = entry;
        }
        else
        {
            keys.Add((JsonNode?)entry);
        }

        var temp = path + ".tmp";
        using (var stream = File.Create(temp))
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            new JsonObject { ["keys"] = keys }.WriteTo(writer);
        }

        File.Move(temp, path, overwrite: true);
        return null;
    }

    /// <summary>Runs <c>add-trusted-key --file F --key-id ID --public-key-file P --expect-fingerprint HEX [--days N]</c>. Returns an exit code.</summary>
    public static int Run(string[] args, TextWriter output)
    {
        string? Option(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        var file = Option("--file");
        var keyId = Option("--key-id");
        var keyFile = Option("--public-key-file");
        var fingerprint = Option("--expect-fingerprint");
        if (file is null || keyId is null || keyFile is null || fingerprint is null)
        {
            output.WriteLine("usage: add-trusted-key --file <trusted keys file> --key-id <id> --public-key-file <export file> --expect-fingerprint <hex> [--days <n>]");
            return 64;
        }

        byte[] spki;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(keyFile));
            spki = Convert.FromBase64String(doc.RootElement.GetProperty("publicKey").GetString() ?? "");
        }
        catch (Exception e) when (e is IOException or JsonException or FormatException or KeyNotFoundException or InvalidOperationException)
        {
            output.WriteLine("the public key file cannot be read: " + e.GetType().Name);
            return 65;
        }

        var days = int.TryParse(Option("--days"), out var d) && d > 0 ? d : 3650;
        var now = DateTimeOffset.UtcNow;
        var refusal = AddOrReplace(file, keyId, spki, fingerprint, now, now.AddDays(days));
        output.WriteLine(refusal is null ? $"trusted key '{keyId}' written to {file}" : "refused: " + refusal);
        return refusal is null ? 0 : 1;
    }
}
