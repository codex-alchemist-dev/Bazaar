using System.Text.Json;
using Bazaar.Client.ServerAddress.Abstractions;

namespace Bazaar.Client.ServerAddress;

/// <summary>
/// The saved server address: <c>client.json</c> in the client's data directory, holding <c>server.url</c> and <c>server.keyHashPin</c> and
/// nothing else the sign-in cares about. It never holds a credential. Writes go through a temporary file and a rename.
/// </summary>
public sealed class ServerAddressFile(string dataDir) : IServerAddressStore
{
    /// <summary>The file name inside the data directory.</summary>
    public const string FileName = "client.json";

    private string Path => System.IO.Path.Combine(dataDir, FileName);

    /// <inheritdoc />
    public ServerAddressSetting? Load()
    {
        if (!File.Exists(Path)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(Path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new ServerAddressFileDamagedException(Path + " is not a JSON object.");
            if (!doc.RootElement.TryGetProperty("server", out var server)) return null;
            if (server.ValueKind != JsonValueKind.Object) throw new ServerAddressFileDamagedException(Path + " has a server entry that is not an object.");
            var url = Read(server, "url");
            return string.IsNullOrWhiteSpace(url) ? null : new ServerAddressSetting(url.Trim(), Read(server, "keyHashPin")?.Trim());
        }
        catch (JsonException ex)
        {
            throw new ServerAddressFileDamagedException(Path + " is not valid JSON.", ex);
        }
    }

    /// <inheritdoc />
    public void Save(ServerAddressSetting? setting)
    {
        if (setting is null)
        {
            if (File.Exists(Path)) File.Delete(Path);
            return;
        }

        Directory.CreateDirectory(dataDir);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("server");
            writer.WriteString("url", setting.Url);
            if (!string.IsNullOrWhiteSpace(setting.KeyHashPin)) writer.WriteString("keyHashPin", setting.KeyHashPin);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        var temporary = Path + ".tmp";
        File.WriteAllBytes(temporary, buffer.ToArray());
        File.Move(temporary, Path, overwrite: true);
    }

    private static string? Read(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
