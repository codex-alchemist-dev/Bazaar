using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Bazaar.Client.LocalInference.Models;

/// <summary>
/// One pinned public key for model manifests (doc 31, Questions 6): an ECDSA P-256 key as base64 SubjectPublicKeyInfo,
/// with a key id and an optional validity window. This is the model-manifest key, separate from the update key.
/// </summary>
public sealed partial record TrustedManifestKey(string KeyId, string PublicKey, DateTimeOffset? NotBefore = null, DateTimeOffset? NotAfter = null)
{
    /// <summary>True when the id is a plain token that can sit before the '.' in a signature.</summary>
    public static bool IsValidKeyId(string? keyId) => keyId is not null && KeyIdRegex().IsMatch(keyId);

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex KeyIdRegex();
}

/// <summary>
/// The pinned, operator-editable list of keys whose signatures are accepted. The shipped default is empty, so every
/// signed manifest is rejected until the operator adds a key. A key id appears once.
/// </summary>
public sealed class ManifestTrustRoot
{
    /// <summary>File name used for the list inside the install profile folder.</summary>
    public const string FileName = "model-manifest-keys.json";

    private readonly Dictionary<string, TrustedManifestKey> _keys;

    public ManifestTrustRoot(IEnumerable<TrustedManifestKey> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        _keys = new Dictionary<string, TrustedManifestKey>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            Validate(key);
            if (!_keys.TryAdd(key.KeyId, key))
            {
                throw new ModelFormatException($"Trusted key id '{key.KeyId}' is listed more than once.");
            }
        }
    }

    /// <summary>The shipped default: no keys.</summary>
    public static ManifestTrustRoot Empty { get; } = new([]);

    public IReadOnlyCollection<TrustedManifestKey> Keys => _keys.Values;

    public bool TryGet(string keyId, out TrustedManifestKey key) => _keys.TryGetValue(keyId, out key!);

    /// <summary>Reads the list from a file. A missing file is the empty list; a malformed file throws, never a partial list.</summary>
    public static ManifestTrustRoot Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            return Empty;
        }

        TrustFile? file;
        try
        {
            file = JsonSerializer.Deserialize(File.ReadAllText(path), ManifestTrustJsonContext.Default.TrustFile);
        }
        catch (JsonException error)
        {
            throw new ModelFormatException($"Trusted key list is not valid: {error.Message}", error);
        }

        return new ManifestTrustRoot(file?.Keys ?? throw new ModelFormatException("Trusted key list is empty or has no 'keys' array."));
    }

    /// <summary>Writes the list to a file, replacing it.</summary>
    public void Save(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        File.WriteAllText(path, JsonSerializer.Serialize(new TrustFile(_keys.Values.OrderBy(k => k.KeyId, StringComparer.Ordinal).ToList()), ManifestTrustJsonContext.Default.TrustFile));
    }

    private static void Validate(TrustedManifestKey key)
    {
        if (key is null || !TrustedManifestKey.IsValidKeyId(key.KeyId))
        {
            throw new ModelFormatException("Trusted key id must be 1 to 64 letters, digits, '_' or '-'.");
        }

        if (key.NotBefore is { } from && key.NotAfter is { } to && to < from)
        {
            throw new ModelFormatException($"Trusted key '{key.KeyId}' ends before it starts.");
        }

        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key.PublicKey), out _);
            if (ecdsa.KeySize != 256 || ecdsa.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7")
            {
                throw new ModelFormatException($"Trusted key '{key.KeyId}' is not an ECDSA P-256 key.");
            }
        }
        catch (Exception error) when (error is FormatException or CryptographicException or ArgumentException)
        {
            throw new ModelFormatException($"Trusted key '{key.KeyId}' is not a valid base64 SubjectPublicKeyInfo key.", error);
        }
    }
}

internal sealed record TrustFile(List<TrustedManifestKey> Keys);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, WriteIndented = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(TrustFile))]
internal sealed partial class ManifestTrustJsonContext : JsonSerializerContext
{
}
