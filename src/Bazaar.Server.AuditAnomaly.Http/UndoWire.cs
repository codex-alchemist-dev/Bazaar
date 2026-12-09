using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace Bazaar.Server.AuditAnomaly.Http;

/// <summary>What the owner signs to undo one containment (doc 29, Containment undo): the action name and a hash of the containment id.</summary>
public static class ContainmentUndoArgs
{
    /// <summary>Action name in the owner payload.</summary>
    public const string Action = "containment.undo";

    /// <summary>SHA-256 over the length-prefixed containment id, so one approval covers exactly one containment.</summary>
    public static byte[] Hash(Guid containmentId)
    {
        var id = containmentId.ToString("D", CultureInfo.InvariantCulture);
        return SHA256.HashData(Encoding.UTF8.GetBytes(id.Length.ToString(CultureInfo.InvariantCulture) + ":" + id + ";"));
    }
}

/// <summary>The owner payload as it travels. Byte fields are base64.</summary>
public sealed record UndoPayloadDto(
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("approval_id")] Guid ApprovalId,
    [property: JsonPropertyName("args_hash")] string ArgsHashBase64,
    [property: JsonPropertyName("human_id")] Guid HumanId,
    [property: JsonPropertyName("device_id")] string DeviceId,
    [property: JsonPropertyName("issued_at")] DateTimeOffset IssuedAt,
    [property: JsonPropertyName("expires_at")] DateTimeOffset ExpiresAt,
    [property: JsonPropertyName("nonce")] string NonceBase64);

/// <summary>The doc 48 section 8.1 assertion as it travels. Byte fields are base64.</summary>
public sealed record UndoAssertionDto(
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("credential_id")] string CredentialIdBase64,
    [property: JsonPropertyName("authenticator_data")] string AuthenticatorDataBase64,
    [property: JsonPropertyName("client_data_json")] string ClientDataJsonBase64,
    [property: JsonPropertyName("signature")] string SignatureBase64);

/// <summary>The kill switch's signed release (doc 15) for an agent containment. Byte fields are base64.</summary>
public sealed record UndoReleaseDto(
    [property: JsonPropertyName("agent_id")] string AgentId,
    [property: JsonPropertyName("device_id")] string DeviceId,
    [property: JsonPropertyName("nonce")] string NonceBase64,
    [property: JsonPropertyName("expires_at")] DateTimeOffset ExpiresAt,
    [property: JsonPropertyName("signature")] string SignatureBase64);

/// <summary>Body of <c>POST /anomaly/containments/{id}/undo</c>.</summary>
public sealed record UndoRequestDto(
    [property: JsonPropertyName("payload")] UndoPayloadDto? Payload,
    [property: JsonPropertyName("signature")] string? SignatureBase64,
    [property: JsonPropertyName("biometric")] UndoAssertionDto? Biometric,
    [property: JsonPropertyName("release")] UndoReleaseDto? Release = null);

[JsonSerializable(typeof(UndoRequestDto))]
internal sealed partial class UndoJsonContext : JsonSerializerContext;
