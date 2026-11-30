using System.Text.Json;
using Bazaar.Server.Security.Audit;
using Cdax.Core;

namespace Bazaar.Server.ExportFramework;

/// <summary>The audit kinds of the export framework (doc 76 section 5.6).</summary>
public static class ExportAuditKinds
{
    /// <summary>A run was accepted and started.</summary>
    public const string RunStarted = "export.run.started";

    /// <summary>A run finished and every file passed the checks.</summary>
    public const string RunCompleted = "export.run.completed";

    /// <summary>A run was refused or failed.</summary>
    public const string RunFailed = "export.run.failed";

    /// <summary>A round-trip token was issued.</summary>
    public const string TokenIssued = "export.token.issued";
}

/// <summary>
/// Builds and appends the export audit entries. Every entry names the requester as the actor and carries the provider id, the scope,
/// and for a finished run the file hashes and byte totals (section 5.6). Payloads hold hashes and counts, never record data.
/// </summary>
internal sealed class ExportAudit(IAuditLog log, TimeProvider clock)
{
    public Task StartedAsync(Guid runId, ExportRequest request, CancellationToken ct) =>
        AppendAsync(ExportAuditKinds.RunStarted, request.Requester, Payload(runId, request.ProviderId, request.Scope, w =>
            w.WriteBoolean("round_trip", request.IncludeRoundTripToken)), ct);

    public Task TokenIssuedAsync(Guid runId, ExportRequest request, RoundTripToken token, CancellationToken ct) =>
        AppendAsync(ExportAuditKinds.TokenIssued, request.Requester, Payload(runId, request.ProviderId, request.Scope, w =>
        {
            w.WriteString("token_id", token.TokenId);
            w.WriteNumber("expires", token.ExpiresAt.ToUnixTimeSeconds());
        }), ct);

    public Task CompletedAsync(Guid runId, ExportRequest request, IReadOnlyList<ExportFileRef> files, Guid? tokenId, CancellationToken ct) =>
        AppendAsync(ExportAuditKinds.RunCompleted, request.Requester, Payload(runId, request.ProviderId, request.Scope, w =>
        {
            w.WriteNumber("total_bytes", files.Sum(f => f.Bytes));
            if (tokenId is { } id)
            {
                w.WriteString("token_id", id);
            }

            w.WriteStartArray("files");
            foreach (var file in files)
            {
                w.WriteStartObject();
                w.WriteString("path", file.Path);
                w.WriteString("sha256", file.Sha256);
                w.WriteNumber("bytes", file.Bytes);
                w.WriteEndObject();
            }

            w.WriteEndArray();
        }), ct);

    public Task FailedAsync(Guid runId, string providerId, Principal requester, ExportScope scope, string errorCode, CancellationToken ct) =>
        AppendAsync(ExportAuditKinds.RunFailed, requester, Payload(runId, providerId, scope, w => w.WriteString("error_code", errorCode)), ct);

    private Task AppendAsync(string kind, Principal actor, string payload, CancellationToken ct) =>
        log.AppendAsync(new AuditEntry(clock.GetUtcNow(), actor.ToString(), kind, payload), ct);

    private static string Payload(Guid runId, string providerId, ExportScope scope, Action<Utf8JsonWriter> more)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("run_id", runId);
            writer.WriteString("provider", providerId);
            writer.WriteString("scope_kind", scope.Kind);
            if (scope.ScopeId is { } scopeId)
            {
                writer.WriteString("scope_id", scopeId);
            }

            more(writer);
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }
}
