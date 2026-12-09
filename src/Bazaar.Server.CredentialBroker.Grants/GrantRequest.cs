using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bazaar.Server.CredentialBroker.Postgres;
using Bazaar.Server.Identity;

namespace Bazaar.Server.CredentialBroker.Grants;

/// <summary>
/// One grant the owner is asked to approve (doc 48 section 10, grant route): agent, service, credential kind, installation,
/// repositories and permissions. The approval's arguments hash is computed from <see cref="ArgsJson"/>, so approving this
/// request approves exactly these values and nothing else.
/// </summary>
public sealed record GrantRequest(
    string AgentId,
    string Service,
    CredentialKind Kind,
    long InstallationId,
    IReadOnlyCollection<string> Repositories,
    IReadOnlyDictionary<string, string> Permissions,
    GrantDetail? Detail = null)
{
    /// <summary>The tool name every grant approval is filed under (capability class <c>grant-scope</c>, doc 15).</summary>
    public const string ToolName = "credential.grant_scope";

    /// <summary>Longest accepted agent id and service, in characters.</summary>
    public const int MaxIdentifierLength = 128;

    /// <summary>Most repositories or permissions one request may name.</summary>
    public const int MaxEntries = 200;

    /// <summary>The writer's grant for this request.</summary>
    public AgentGrant ToGrant() => new(Kind, InstallationId, Repositories, Permissions);

    /// <summary>
    /// Checks the request with the writer's own rules (<see cref="AgentGrantValidation"/>) plus identifier shape. Returns the
    /// reason text, or null when it is acceptable. Never throws for a bad value.
    /// </summary>
    public string? Problem()
    {
        if (!IsIdentifier(AgentId) || !IsIdentifier(Service))
        {
            return "The agent and the service are required, plain text, and at most 128 characters.";
        }

        if (Repositories is null || Permissions is null || Repositories.Count > MaxEntries || Permissions.Count > MaxEntries)
        {
            return "The repositories and permissions are required and bounded.";
        }

        if (Detail is not null && !Detail.IsWellFormed())
        {
            return "The grant detail needs a short lower-case kind name and a JSON object body.";
        }

        try
        {
            AgentGrantValidation.Check(ToGrant());
        }
        catch (ArgumentException e)
        {
            return e.Message;
        }

        return null;
    }

    /// <summary>
    /// The canonical arguments the approval is bound to: sorted, duplicate-free repositories and permissions with sorted keys. The
    /// hash of these (with the tool name) is what the owner's device signs.
    /// </summary>
    public JsonElement ArgsJson()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("agentId", AgentId);
            w.WriteString("credentialKind", Kind.ToString().ToLowerInvariant());
            if (Detail is not null)
            {
                // Part of the hash: an approval for one detail cannot write another. Absent for a request with no detail, so those hashes are unchanged.
                w.WriteStartObject("detail");
                w.WritePropertyName("body");
                GrantDetail.WriteCanonical(w, Detail.Body);
                w.WriteString("kind", Detail.Kind);
                w.WriteEndObject();
            }

            w.WriteNumber("installationId", InstallationId);
            w.WriteStartObject("permissions");
            foreach (var (name, level) in Permissions.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                w.WriteString(name, level);
            }

            w.WriteEndObject();
            w.WriteStartArray("repositories");
            foreach (var repo in Repositories.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                w.WriteStringValue(repo);
            }

            w.WriteEndArray();
            w.WriteString("service", Service);
            w.WriteEndObject();
        }

        using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(buffer.WrittenSpan));
        return doc.RootElement.Clone();
    }

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= MaxIdentifierLength && value.Trim().Length == value.Length && !value.Any(char.IsControl);
}

/// <summary>Wire form of <see cref="GrantRequest"/>.</summary>
public sealed record GrantRequestDto(
    string? AgentId,
    string? Service,
    string? CredentialKind,
    long InstallationId,
    string[]? Repositories,
    Dictionary<string, string>? Permissions,
    GrantDetailDto? Detail = null)
{
    /// <summary>Maps to the domain request, or null when the kind text is not a known kind name.</summary>
    public GrantRequest? ToRequest()
    {
        if (AgentId is null || Service is null || Repositories is null || Permissions is null || string.IsNullOrEmpty(CredentialKind)
            || char.IsDigit(CredentialKind[0])
            || !Enum.TryParse<CredentialKind>(CredentialKind, ignoreCase: true, out var kind) || !Enum.IsDefined(kind))
        {
            return null;
        }

        GrantDetail? detail = null;
        if (Detail is not null)
        {
            // A detail that is named but empty is a malformed request, never "no detail".
            if (Detail.Kind is null || Detail.Body is not { ValueKind: JsonValueKind.Object } body)
            {
                return null;
            }

            detail = new GrantDetail(Detail.Kind, body);
        }

        return new GrantRequest(AgentId, Service, kind, InstallationId, Repositories, Permissions, detail);
    }
}

/// <summary>Wire form of <see cref="GrantDetail"/>: a kind name and a JSON object body.</summary>
public sealed record GrantDetailDto(string? Kind, JsonElement? Body);

/// <summary>Body of the apply route: the approval and the grant it was filed for.</summary>
public sealed record ApplyGrantDto(Guid ApprovalId, GrantRequestDto? Grant);

/// <summary>Body of the revoke route.</summary>
public sealed record RevokeGrantDto(string? AgentId, string? Service);

/// <summary>Answer of the request route.</summary>
public sealed record GrantRequestedDto(Guid ApprovalId, DateTimeOffset ExpiresAt);

/// <summary>An error answer: a stable code, never secret text.</summary>
public sealed record GrantErrorDto(string Error, string? Detail = null);

/// <summary>Source-generated JSON for the grant routes.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(GrantRequestDto))]
[JsonSerializable(typeof(GrantDetailDto))]
[JsonSerializable(typeof(ApplyGrantDto))]
[JsonSerializable(typeof(RevokeGrantDto))]
[JsonSerializable(typeof(GrantRequestedDto))]
[JsonSerializable(typeof(GrantErrorDto))]
internal sealed partial class GrantJsonContext : JsonSerializerContext;
