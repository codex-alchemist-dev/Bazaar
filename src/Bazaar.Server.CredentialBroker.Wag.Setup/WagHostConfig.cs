using System.Text;
using System.Text.Json;

namespace Bazaar.Server.CredentialBroker.Wag.Setup;

/// <summary>
/// The host configuration file <c>config/wag.json</c> that carries <c>Bazaar:Wag:*</c> (doc 97). The Wag module reads <c>IConfiguration</c>, so
/// the setup step projects the audited install settings into this one small file, which the host adds as an optional JSON source below the
/// environment (the same way as <c>config/kek.json</c>). It holds only Enabled, Issuer and the two numbers; <c>IncludeNickname</c>,
/// <c>IncludeRoles</c> and <c>PublishMetadata</c> are never written, so they stay at their off defaults. No secret is ever in it.
/// </summary>
public static class WagHostConfig
{
    /// <summary>The file, relative to the data root.</summary>
    public const string RelativePath = "config/wag.json";

    /// <summary>The absolute path of the file under <paramref name="dataRoot"/>.</summary>
    public static string PathFor(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        return Path.Combine(dataRoot, "config", "wag.json");
    }

    /// <summary>The file body: the nested form of <c>Bazaar:Wag</c>.</summary>
    public static byte[] Render(bool enabled, string issuer, int assertionSeconds, int maxAssertionsPerMinute)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("Bazaar");
            writer.WriteStartObject("Wag");
            writer.WriteBoolean("Enabled", enabled);
            if (issuer.Length > 0)
            {
                writer.WriteString("Issuer", issuer);
            }

            writer.WriteNumber("AssertionSeconds", assertionSeconds);
            writer.WriteNumber("MaxAssertionsPerMinute", maxAssertionsPerMinute);
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return [.. stream.ToArray(), .. Encoding.UTF8.GetBytes("\n")];
    }

    /// <summary>Writes the file atomically (temp file, then move). Returns the previous bytes (null when none) and whether anything changed.</summary>
    public static (byte[]? Previous, bool Changed) Write(string dataRoot, byte[] body)
    {
        var path = PathFor(dataRoot);
        var previous = File.Exists(path) ? File.ReadAllBytes(path) : null;
        if (previous is not null && previous.AsSpan().SequenceEqual(body))
        {
            return (previous, false);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllBytes(temp, body);
        File.Move(temp, path, overwrite: true);
        return (previous, true);
    }

    /// <summary>Puts the file back as it was: the old bytes, or no file when <paramref name="previous"/> is null.</summary>
    public static void Restore(string dataRoot, byte[]? previous)
    {
        var path = PathFor(dataRoot);
        if (previous is null)
        {
            File.Delete(path);
            return;
        }

        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllBytes(temp, previous);
        File.Move(temp, path, overwrite: true);
    }
}
