using System.Text;
using System.Text.Json;

namespace Bazaar.Server.Setup.IdentityKek;

/// <summary>
/// The host configuration file that carries the bootstrap key reference chosen in setup step 5 (doc 45, <c>custody.kekRef</c>). The
/// host reads it as <c>Bazaar:Host:KekReference</c> (<c>KekHostOptions</c>) once it knows the data root, below environment variables so an
/// operator override still wins. The file holds only the reference (<c>env:</c>, <c>file:</c>, <c>dpapi:</c> or <c>systemd-creds:</c> form),
/// never a secret value. Separate from <see cref="IdentityKekHostConfig"/>, which holds the identity provider kind.
/// </summary>
public static class CustodyHostConfig
{
    /// <summary>The configuration key the KEK module reads.</summary>
    public const string KekReferenceKey = "Bazaar:Host:KekReference";

    /// <summary>The file, relative to the data root.</summary>
    public const string RelativePath = "config/custody.json";

    /// <summary>The absolute path of the file under <paramref name="dataRoot"/>.</summary>
    public static string PathFor(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        return Path.Combine(dataRoot, "config", "custody.json");
    }

    /// <summary>The file body for <paramref name="reference"/>: the nested form of <see cref="KekReferenceKey"/>.</summary>
    public static byte[] Render(string reference)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reference);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("Bazaar");
            writer.WriteStartObject("Host");
            writer.WriteString("KekReference", reference);
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return [.. stream.ToArray(), .. Encoding.UTF8.GetBytes("\n")];
    }

    /// <summary>Writes the file atomically and returns the previous bytes, or null when there was no file.</summary>
    public static byte[]? Write(string dataRoot, string reference)
    {
        var path = PathFor(dataRoot);
        var body = Render(reference);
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
