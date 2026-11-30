using Cdax.Core;

namespace Bazaar.Server.ExportFramework;

/// <summary>
/// A request to run one export provider (doc 76 section 5.3). The caller names the provider id; there is no selector.
/// </summary>
/// <param name="ProviderId">The provider id, for example <c>csv.table</c>.</param>
/// <param name="Requester">Who asked. The registry checks this principal's rights over <paramref name="Scope"/> before a provider runs.</param>
/// <param name="Scope">What to export.</param>
/// <param name="Parameters">Provider parameters (for example <c>dataset</c>). A provider ignores keys it does not know.</param>
/// <param name="IncludeRoundTripToken">True to embed a signed round-trip token (section 6.3). Refused for a provider that cannot round trip.</param>
public sealed record ExportRequest(
    string ProviderId,
    Principal Requester,
    ExportScope Scope,
    IReadOnlyDictionary<string, string> Parameters,
    bool IncludeRoundTripToken);

/// <summary>One file a run produced: path inside the run, media type, size and SHA-256 (lower-case hex).</summary>
public sealed record ExportFileRef(string Path, string MediaType, long Bytes, string Sha256);

/// <summary>
/// The outcome of a run. Errors are data (doc 76 section 5.3, as in Resibo): a failed run has <see cref="Ok"/> false and an
/// <see cref="ErrorCode"/> from <see cref="ExportErrorCodes"/>; nothing crosses the module boundary as an exception.
/// </summary>
public sealed record ExportResult(
    bool Ok,
    string RunId,
    string ProviderId,
    string FormatVersion,
    IReadOnlyList<ExportFileRef> Files,
    string? RoundTripToken,
    string? ErrorCode,
    string? ErrorDetail);

/// <summary>Error codes of <see cref="ExportResult.ErrorCode"/>. Details never carry exception text or record data.</summary>
public static class ExportErrorCodes
{
    /// <summary>The request is null or malformed (empty provider id, bad scope, missing requester).</summary>
    public const string InvalidRequest = "invalid_request";

    /// <summary>No provider with that id is registered.</summary>
    public const string UnknownProvider = "unknown_provider";

    /// <summary>The requester may not export this scope (agents never may, doc 44 section 4.1).</summary>
    public const string Forbidden = "forbidden";

    /// <summary>The provider does not serve this scope kind.</summary>
    public const string ScopeUnsupported = "scope_unsupported";

    /// <summary>A round-trip token was asked for from a provider that cannot round trip.</summary>
    public const string RoundTripUnsupported = "round_trip_unsupported";

    /// <summary>A round-trip token was asked for and could not be signed. Fail closed: no export without a token.</summary>
    public const string TokenUnavailable = "token_unavailable";

    /// <summary>The audit log could not record the run start. Fail closed.</summary>
    public const string AuditUnavailable = "audit_unavailable";

    /// <summary>The provider threw. The detail names the exception type only.</summary>
    public const string ProviderFailed = "provider_failed";

    /// <summary>The provider produced no file.</summary>
    public const string NoOutput = "no_output";

    /// <summary>A provider file path is empty, absolute, drive-qualified or contains <c>..</c>.</summary>
    public const string InvalidOutputPath = "invalid_output_path";

    /// <summary>The run wrote more than <c>export.max_run_bytes</c>.</summary>
    public const string RunTooLarge = "run_too_large";

    /// <summary>An output archive failed the outbound archive-bomb check (doc 76 section 5.3).</summary>
    public const string ArchiveBomb = "archive_bomb";

    /// <summary>An output archive could not be read back.</summary>
    public const string ArchiveInvalid = "archive_invalid";

    /// <summary>The file store failed.</summary>
    public const string StorageFailed = "storage_failed";
}
