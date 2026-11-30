using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bazaar.Server.HardwareProbe.Postgres;

/// <summary>The stored form of a profile's facts and notes (column <c>hardware_profile.profile</c>). Enums are written as names.</summary>
internal sealed record StoredProfile(List<StoredFact> Facts, List<StoredNote> Notes);

internal sealed record StoredFact(FacetKind Kind, string DeviceKey, string Attribute, string Value, string Source, ClaimConfidence Confidence);

internal sealed record StoredNote(string Code, string Detail);

/// <summary>Source-generated JSON for the stored profile (AOT safe).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, UseStringEnumConverter = true)]
[JsonSerializable(typeof(StoredProfile))]
[JsonSerializable(typeof(Dictionary<string, int>))]
internal sealed partial class ProfileJsonContext : JsonSerializerContext
{
}

internal static class ProfileJson
{
    public static string Write(HardwareProfile profile) => JsonSerializer.Serialize(
        new StoredProfile(
            [.. profile.Facts.Select(f => new StoredFact(f.Kind, f.DeviceKey, f.Attribute, f.Value, f.Source, f.Confidence))],
            [.. profile.Notes.Select(n => new StoredNote(n.Code, n.Detail))]),
        ProfileJsonContext.Default.StoredProfile);

    public static (IReadOnlyList<MergedFact> Facts, IReadOnlyList<ProbeNote> Notes) Read(string json)
    {
        var stored = JsonSerializer.Deserialize(json, ProfileJsonContext.Default.StoredProfile)
            ?? throw new InvalidOperationException("A stored hardware profile is empty.");
        return (
            [.. stored.Facts.Select(f => new MergedFact(f.Kind, f.DeviceKey, f.Attribute, f.Value, f.Source, f.Confidence))],
            [.. stored.Notes.Select(n => new ProbeNote(n.Code, n.Detail))]);
    }

    public static string WriteCounts(IReadOnlyDictionary<string, int> counts) =>
        JsonSerializer.Serialize(new Dictionary<string, int>(counts, StringComparer.Ordinal), ProfileJsonContext.Default.DictionaryStringInt32);

    public static IReadOnlyDictionary<string, int> ReadCounts(string json) =>
        JsonSerializer.Deserialize(json, ProfileJsonContext.Default.DictionaryStringInt32) ?? [];
}
