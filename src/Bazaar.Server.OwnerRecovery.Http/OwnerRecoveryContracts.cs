using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace Bazaar.Server.OwnerRecovery.Http;

/// <summary>
/// The owner-recovery wire shapes (docs/design/48 sections 7 and 7a, PROPOSED). Binary fields travel as standard base64. No reply
/// carries a nonce, a key, a share or a signature; only the one-time enrolment code in <see cref="OwnerRecoveryCompleteReplyDto"/>, once.
/// </summary>
public static class OwnerRecoveryRoutes
{
    /// <summary>POST <see cref="OwnerRecoveryChallengeRequestDto"/> (no bearer). Answers <see cref="OwnerRecoveryChallengeReplyDto"/>.</summary>
    public const string Challenge = "/owner-recovery/challenge";

    /// <summary>POST <see cref="OwnerRecoveryAssertionRequestDto"/> (no bearer). Answers <see cref="OwnerRecoveryReplyDto"/>.</summary>
    public const string Initiate = "/owner-recovery/initiate";

    /// <summary>POST <see cref="OwnerRecoveryAssertionRequestDto"/> (no bearer). Answers <see cref="OwnerRecoveryReplyDto"/>.</summary>
    public const string Assert = "/owner-recovery/assert";

    /// <summary>POST <see cref="OwnerRecoveryCompleteRequestDto"/> (no bearer). Answers <see cref="OwnerRecoveryCompleteReplyDto"/>.</summary>
    public const string Complete = "/owner-recovery/complete";

    /// <summary>POST <see cref="OwnerRecoveryCancelRequestDto"/> (owner bearer). Answers <see cref="OwnerRecoveryReplyDto"/>.</summary>
    public const string Cancel = "/owner-recovery/cancel";

    /// <summary>GET (owner bearer). Answers <see cref="OwnerRecoveryCaseDto"/>.</summary>
    public const string Case = "/owner-recovery/case";
}

/// <summary>Asks for the challenge a backup owner's hardware key signs.</summary>
public sealed record OwnerRecoveryChallengeRequestDto([property: JsonPropertyName("memberId")] string? MemberId);

/// <summary>The challenge to sign. Unknown members get the same shape as known ones.</summary>
/// <param name="CaseId">The case the challenge is for (a fresh id when none is open yet).</param>
/// <param name="Challenge">The WebAuthn challenge bytes, base64.</param>
/// <param name="RelyingPartyId">The relying-party id the key signs for.</param>
public sealed record OwnerRecoveryChallengeReplyDto(
    [property: JsonPropertyName("caseId")] string CaseId,
    [property: JsonPropertyName("challenge")] string Challenge,
    [property: JsonPropertyName("relyingPartyId")] string RelyingPartyId);

/// <summary>A member's hardware-key assertion (the packed layout of <c>Fido2AssertionVerifier.EncodeAssertion</c>, base64).</summary>
public sealed record OwnerRecoveryAssertionRequestDto(
    [property: JsonPropertyName("memberId")] string? MemberId,
    [property: JsonPropertyName("assertion")] string? Assertion);

/// <summary>Completion request: names the case and carries the assertion of a member who already took part.</summary>
public sealed record OwnerRecoveryCompleteRequestDto(
    [property: JsonPropertyName("caseId")] string? CaseId,
    [property: JsonPropertyName("memberId")] string? MemberId,
    [property: JsonPropertyName("assertion")] string? Assertion);

/// <summary>The biometric assertion of the cancelling owner device (doc 48 section 8.1).</summary>
public sealed record OwnerRecoveryBiometricDto(
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("credentialId")] string? CredentialId,
    [property: JsonPropertyName("authenticatorData")] string? AuthenticatorData,
    [property: JsonPropertyName("clientDataJson")] string? ClientDataJson,
    [property: JsonPropertyName("signature")] string? Signature);

/// <summary>
/// Cancel request. <c>approvalId</c>, <c>nonce</c>, <c>issuedAt</c> and <c>expiresAt</c> complete the owner payload the device signed
/// (action <see cref="OwnerRecoveryCancel.Action"/>, args hash <see cref="OwnerRecoveryCancel.ArgsHash"/>, the token's human and device);
/// the biometric assertion signs the challenge of that same payload.
/// </summary>
public sealed record OwnerRecoveryCancelRequestDto(
    [property: JsonPropertyName("caseId")] string? CaseId,
    [property: JsonPropertyName("approvalId")] Guid ApprovalId,
    [property: JsonPropertyName("nonce")] string? Nonce,
    [property: JsonPropertyName("issuedAt")] DateTimeOffset IssuedAt,
    [property: JsonPropertyName("expiresAt")] DateTimeOffset ExpiresAt,
    [property: JsonPropertyName("signature")] string? Signature,
    [property: JsonPropertyName("biometric")] OwnerRecoveryBiometricDto? Biometric);

/// <summary>A plain outcome. <paramref name="Reason"/> is a fixed code, never key material.</summary>
public sealed record OwnerRecoveryReplyDto(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("caseId")] string? CaseId = null,
    [property: JsonPropertyName("state")] string? State = null,
    [property: JsonPropertyName("lockEndsAt")] DateTimeOffset? LockEndsAt = null,
    [property: JsonPropertyName("acceptedCount")] int? AcceptedCount = null);

/// <summary>Completion outcome. <paramref name="EnrolmentCode"/> is set once, on success, and is never logged.</summary>
public sealed record OwnerRecoveryCompleteReplyDto(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("enrolmentCode")] string? EnrolmentCode = null);

/// <summary>What an owner device sees of the open case. Never the nonce.</summary>
public sealed record OwnerRecoveryCaseDto(
    [property: JsonPropertyName("caseId")] string CaseId,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("initiatedBy")] string InitiatedBy,
    [property: JsonPropertyName("initiatedAt")] DateTimeOffset InitiatedAt,
    [property: JsonPropertyName("lockEndsAt")] DateTimeOffset? LockEndsAt,
    [property: JsonPropertyName("acceptedCount")] int AcceptedCount,
    [property: JsonPropertyName("threshold")] int Threshold);

/// <summary>What the cancelling owner device signs (action and args hash), shared by the server and the client.</summary>
public static class OwnerRecoveryCancel
{
    /// <summary>The owner-payload action name.</summary>
    public const string Action = "owner_recovery.cancel";

    /// <summary>SHA-256 over a domain tag, a zero byte and the case id: binds the signature to this one case.</summary>
    public static byte[] ArgsHash(string caseId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(caseId);
        return SHA256.HashData(Encoding.UTF8.GetBytes("bazaar.owner-recovery.cancel.v1\0" + caseId));
    }
}

/// <summary>Source-generated JSON for the recovery contracts (camelCase, nulls omitted, unknown members skipped).</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip)]
[JsonSerializable(typeof(OwnerRecoveryChallengeRequestDto))]
[JsonSerializable(typeof(OwnerRecoveryChallengeReplyDto))]
[JsonSerializable(typeof(OwnerRecoveryAssertionRequestDto))]
[JsonSerializable(typeof(OwnerRecoveryCompleteRequestDto))]
[JsonSerializable(typeof(OwnerRecoveryCancelRequestDto))]
[JsonSerializable(typeof(OwnerRecoveryReplyDto))]
[JsonSerializable(typeof(OwnerRecoveryCompleteReplyDto))]
[JsonSerializable(typeof(OwnerRecoveryCaseDto))]
public sealed partial class OwnerRecoveryJsonContext : JsonSerializerContext;
