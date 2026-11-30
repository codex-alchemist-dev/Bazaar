using System.Text.Json.Serialization;

namespace Bazaar.Contracts.Restore;

/// <summary>
/// The restore routes (docs/design/33 "Restore rules", docs/design/48 sections 6 and 7). Only the owner may call them. The bundle is
/// named by file name inside the operator's restore inbox, never by path. The passphrase travels only in the start body.
/// </summary>
public static class RestoreRoutes
{
    /// <summary>POST <see cref="RestoreStartDto"/>. Answers 202 with <see cref="RestoreStatusDto"/>.</summary>
    public const string Start = "/restore/start";

    /// <summary>GET template. Answers <see cref="RestoreStatusDto"/>.</summary>
    public const string StatusTemplate = "/restore/{restoreId}";

    /// <summary>POST template <see cref="RestoreConfirmWritesDto"/>. Answers <see cref="RestoreStatusDto"/>.</summary>
    public const string ConfirmWritesTemplate = "/restore/{restoreId}/confirm-writes";

    /// <summary>The status path of one restore.</summary>
    public static string Status(string restoreId) => "/restore/" + Uri.EscapeDataString(restoreId);

    /// <summary>The confirm-writes path of one restore.</summary>
    public static string ConfirmWrites(string restoreId) => Status(restoreId) + "/confirm-writes";
}

/// <summary>The fixed state names of <see cref="RestoreStatusDto.State"/>.</summary>
public static class RestoreStateNames
{
    /// <summary>Created, not running yet.</summary>
    public const string NotStarted = "not_started";

    /// <summary>A step is running. Writes are off.</summary>
    public const string Running = "running";

    /// <summary>Restored and verified; read-only until the owner confirms.</summary>
    public const string AwaitingOwnerConfirmation = "awaiting_owner_confirmation";

    /// <summary>The owner confirmed and writes are on. Terminal.</summary>
    public const string WritesEnabled = "writes_enabled";

    /// <summary>A step failed. Writes stay off. Terminal.</summary>
    public const string Failed = "failed";
}

/// <summary>
/// Starts a restore. <see cref="Passphrase"/> is secret: the server never logs, echoes or stores it. The client should drop its copy
/// as soon as the request is sent.
/// </summary>
/// <param name="BundleName">The file name of the sealed recovery bundle inside the server's restore inbox. Never a path.</param>
/// <param name="Passphrase">The passphrase the bundle is sealed under.</param>
/// <param name="RecoveryCaseId">The completed owner recovery case (doc 48 section 7) this restore is bound to.</param>
/// <param name="RestoreId">Optional id the owner picks, so that the overwrite confirmation can name it. The server makes one when null.</param>
/// <param name="PointInTime">Restore the database to this UTC time, or null for the end of the last backup set.</param>
/// <param name="OverwriteConfirmedRestoreId">
/// The owner's explicit consent to restore over a populated install. It must equal <see cref="RestoreId"/>, so it cannot be reused.
/// </param>
public sealed record RestoreStartDto(
    [property: JsonPropertyName("bundleName")] string BundleName,
    [property: JsonPropertyName("passphrase")] string Passphrase,
    [property: JsonPropertyName("recoveryCaseId")] string RecoveryCaseId,
    [property: JsonPropertyName("restoreId")] string? RestoreId = null,
    [property: JsonPropertyName("pointInTime")] DateTimeOffset? PointInTime = null,
    [property: JsonPropertyName("overwriteConfirmedRestoreId")] string? OverwriteConfirmedRestoreId = null)
{
    /// <summary>Never prints the passphrase.</summary>
    public override string ToString() => "RestoreStartDto { passphrase redacted }";
}

/// <summary>
/// The owner's confirmation that writes may be enabled (doc 48 section 7). The two assertions are opaque to the route: the hardware
/// key assertion and the biometric check on the new device, both base64.
/// </summary>
/// <param name="ConfirmedRestoreId">Must equal the restore id in the path.</param>
/// <param name="Assertion">The hardware-key assertion, base64.</param>
/// <param name="BiometricAssertion">The biometric assertion, base64.</param>
public sealed record RestoreConfirmWritesDto(
    [property: JsonPropertyName("confirmedRestoreId")] string ConfirmedRestoreId,
    [property: JsonPropertyName("assertion")] string Assertion,
    [property: JsonPropertyName("biometricAssertion")] string BiometricAssertion);

/// <summary>Where a restore stands. Carries ids, fixed codes and counts only, never a path, a passphrase or wizard text.</summary>
/// <param name="RestoreId">The restore id.</param>
/// <param name="State">One of <see cref="RestoreStateNames"/>.</param>
/// <param name="FailedStep">The wizard step that failed, from a fixed list; null unless failed.</param>
/// <param name="Error">A fixed error code; null unless the call failed or the restore failed.</param>
/// <param name="AuditRowsVerified">Audit rows verified after the anchor, when known.</param>
public sealed record RestoreStatusDto(
    [property: JsonPropertyName("restoreId")] string RestoreId,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("failedStep")] string? FailedStep = null,
    [property: JsonPropertyName("error")] string? Error = null,
    [property: JsonPropertyName("auditRowsVerified")] int? AuditRowsVerified = null);

/// <summary>The body of every error answer: a fixed code.</summary>
/// <param name="Error">The code.</param>
public sealed record RestoreErrorDto([property: JsonPropertyName("error")] string Error);

/// <summary>Source-generated JSON metadata for the restore contracts.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip)]
[JsonSerializable(typeof(RestoreStartDto))]
[JsonSerializable(typeof(RestoreConfirmWritesDto))]
[JsonSerializable(typeof(RestoreStatusDto))]
[JsonSerializable(typeof(RestoreErrorDto))]
public sealed partial class RestoreContractsJsonContext : JsonSerializerContext;
