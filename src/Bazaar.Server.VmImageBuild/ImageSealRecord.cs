using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bazaar.Server.VmImageBuild;

/// <summary>A tool pinned in the image, as written to the seal record.</summary>
public sealed record SealedTool(string Name, string Version);

/// <summary>
/// The record written next to a sealed image (<c>&lt;image id&gt;.seal.json</c>): what the sealer recorded plus what the build knows. The
/// image is named by file name only, so the image directory can move. The database row of the golden image is made from this record by the
/// provisioning wave; this module writes no database.
/// </summary>
public sealed record ImageSealRecord(
    Guid ImageId,
    string Os,
    int Version,
    string Sha256,
    string GuestAgentVersion,
    string GuestAgentSha256,
    string BaseImageSha256,
    string ImageFileName,
    IReadOnlyList<SealedTool> PinnedTools,
    DateTimeOffset BuiltAtUtc);

/// <summary>Source-generated JSON for the seal record. Unknown fields are refused.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Disallow,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    WriteIndented = true)]
[JsonSerializable(typeof(ImageSealRecord))]
internal sealed partial class ImageSealJsonContext : JsonSerializerContext
{
}

/// <summary>Reads and writes seal records.</summary>
public static class ImageSealRecordJson
{
    /// <summary>Parses a record. Malformed JSON or unknown fields throw <see cref="JsonException"/>.</summary>
    public static ImageSealRecord Load(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return JsonSerializer.Deserialize(json, ImageSealJsonContext.Default.ImageSealRecord)
            ?? throw new JsonException("The seal record is empty.");
    }

    /// <summary>Writes a record as indented JSON.</summary>
    public static string Save(ImageSealRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return JsonSerializer.Serialize(record, ImageSealJsonContext.Default.ImageSealRecord);
    }
}
