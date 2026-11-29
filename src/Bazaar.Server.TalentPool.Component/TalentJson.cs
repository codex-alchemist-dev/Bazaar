using System.Text.Json.Serialization;

namespace Bazaar.Server.TalentPool.Component;

/// <summary>Source-generated JSON for the Soul version preferences written at hire.</summary>
[JsonSerializable(typeof(HirePreferences))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal sealed partial class TalentJson : JsonSerializerContext;

/// <summary>Soul version preferences written at hire.</summary>
internal sealed record HirePreferences(string Template, string ContentSha, IReadOnlyList<string> ToolAllowlist);
