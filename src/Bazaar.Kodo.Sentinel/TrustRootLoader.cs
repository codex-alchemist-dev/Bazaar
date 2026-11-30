using System.Text.Json;
using Cdax.Kodo.Runtime;

namespace Bazaar.Kodo.Sentinel;

/// <summary>
/// Reads the pinned install trust root (doc 46 section 6.1) from a JSON file the operator controls: an object with a <c>keys</c> list,
/// each key having <c>keyId</c>, <c>algorithm</c> (<c>rsa-pkcs1-sha256</c>), <c>publicKey</c> (base64 SubjectPublicKeyInfo),
/// <c>notBefore</c> and <c>notAfter</c> (ISO 8601). A missing or malformed file is an error, never an empty trust root that would look
/// like a working one.
/// </summary>
public static class TrustRootLoader
{
    /// <summary>Loads the trust root from <paramref name="path"/>.</summary>
    /// <exception cref="InvalidDataException">The file is missing, malformed, or lists no key.</exception>
    public static RuntimeTrustRoot Load(string path)
    {
        if (!File.Exists(path))
        {
            throw new InvalidDataException($"The trusted keys file '{path}' does not exist.");
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
            if (!document.RootElement.TryGetProperty("keys", out JsonElement keys) || keys.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("The trusted keys file has no 'keys' list.");
            }

            var parsed = new List<TrustedKey>();
            foreach (JsonElement key in keys.EnumerateArray())
            {
                parsed.Add(new TrustedKey(
                    key.GetProperty("keyId").GetString() ?? "",
                    key.GetProperty("algorithm").GetString() ?? "",
                    Convert.FromBase64String(key.GetProperty("publicKey").GetString() ?? ""),
                    key.GetProperty("notBefore").GetDateTimeOffset(),
                    key.GetProperty("notAfter").GetDateTimeOffset()));
            }

            if (parsed.Count == 0)
            {
                throw new InvalidDataException("The trusted keys file lists no key, so nothing could be trusted.");
            }

            return new RuntimeTrustRoot(parsed);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            throw new InvalidDataException($"The trusted keys file is malformed: {ex.GetType().Name}.", ex);
        }
    }
}
