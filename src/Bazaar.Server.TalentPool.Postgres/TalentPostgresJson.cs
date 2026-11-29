using System.Text.Json.Serialization;

namespace Bazaar.Server.TalentPool.Postgres;

/// <summary>Source-generated JSON for the manifest column (<c>talent_template.manifest</c>). Same options as the component's <c>TalentJson</c>.</summary>
[JsonSerializable(typeof(SoulManifest))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal sealed partial class TalentPostgresJson : JsonSerializerContext;
