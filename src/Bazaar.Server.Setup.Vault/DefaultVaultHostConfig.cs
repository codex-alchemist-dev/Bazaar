using System.Text;
using System.Text.Json;

namespace Bazaar.Server.Setup.Vault;

/// <summary>
/// The host configuration file that carries the install's default Vault (doc 45 step 13a, PROPOSED): the repository, the Vault id and the
/// writer identity the memory module, the Vault and the Constellation read as <c>Memory:Vault:*</c> and <c>Constellation:VaultId</c>.
/// The host adds the file below environment variables (<c>config/vault.json</c> under the data root), so an operator's own values win.
/// The file holds names, a path and an id; never a secret.
/// </summary>
public static class DefaultVaultHostConfig
{
    /// <summary>The file, relative to the data root.</summary>
    public const string RelativePath = "config/vault.json";

    /// <summary>Configuration key of the repository path.</summary>
    public const string RepoPathKey = "Memory:Vault:RepoPath";

    /// <summary>Configuration key of the Vault id.</summary>
    public const string VaultIdKey = "Memory:Vault:VaultId";

    /// <summary>Configuration key of the committer name.</summary>
    public const string WriterNameKey = "Memory:Vault:WriterName";

    /// <summary>Configuration key of the committer email.</summary>
    public const string WriterEmailKey = "Memory:Vault:WriterEmail";

    /// <summary>Configuration key of the agent author email format (must contain <c>{agent}</c>).</summary>
    public const string AuthorEmailFormatKey = "Memory:Vault:AuthorEmailFormat";

    /// <summary>Configuration key the Constellation reads for its graph's Vault.</summary>
    public const string ConstellationVaultIdKey = "Constellation:VaultId";

    /// <summary>The absolute path of the file under <paramref name="dataRoot"/>.</summary>
    public static string PathFor(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        return Path.Combine(dataRoot, "config", "vault.json");
    }

    /// <summary>The file body: the six keys in nested JSON form (<c>Memory:Vault:*</c> and <c>Constellation:VaultId</c>).</summary>
    public static byte[] Render(string repoPath, Guid vaultId, string writerName, string writerEmail, string authorEmailFormat)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("Memory");
            writer.WriteStartObject("Vault");
            writer.WriteString("RepoPath", repoPath);
            writer.WriteString("VaultId", vaultId.ToString());
            writer.WriteString("WriterName", writerName);
            writer.WriteString("WriterEmail", writerEmail);
            writer.WriteString("AuthorEmailFormat", authorEmailFormat);
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteStartObject("Constellation");
            writer.WriteString("VaultId", vaultId.ToString());
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return [.. stream.ToArray(), .. Encoding.UTF8.GetBytes("\n")];
    }

    /// <summary>Reads one configuration key from the file, or null when the file or the key is absent or unreadable.</summary>
    public static string? ReadValue(string dataRoot, string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (string.IsNullOrWhiteSpace(dataRoot))
        {
            return null;
        }

        var path = PathFor(dataRoot);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            var element = document.RootElement;
            foreach (var part in key.Split(':'))
            {
                if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(part, out element))
                {
                    return null;
                }
            }

            return element.ValueKind == JsonValueKind.String ? element.GetString() : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Writes the file atomically and returns the previous bytes, or null when there was no file.</summary>
    public static byte[]? Write(string dataRoot, byte[] body)
    {
        var path = PathFor(dataRoot);
        var previous = File.Exists(path) ? File.ReadAllBytes(path) : null;
        if (previous is not null && previous.AsSpan().SequenceEqual(body))
        {
            return previous;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllBytes(temp, body);
        File.Move(temp, path, overwrite: true);
        return previous;
    }

    /// <summary>Puts the file back as it was: <paramref name="previous"/> bytes, or removes it when null.</summary>
    public static void Restore(string dataRoot, byte[]? previous)
    {
        var path = PathFor(dataRoot);
        if (previous is null)
        {
            File.Delete(path);
            return;
        }

        File.WriteAllBytes(path, previous);
    }
}
