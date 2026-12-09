using System.Text.Json;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.Readers;

namespace Bazaar.Server.ReaderSessions;

/// <summary>
/// Runs a structured reader session and stores the outcome (doc 15, "Hand-over rows and delivery"). The reader's output is stored only
/// as validated fields; a quarantined payload keeps its reject code and no text. Every stored outcome is audited.
/// </summary>
public sealed class HandoverIntake : IHandoverIntake
{
    private readonly IReaderSessionRunner _runner;
    private readonly IHandoverStore _store;
    private readonly IAuditLog _audit;
    private readonly TimeProvider _time;

    public HandoverIntake(IReaderSessionRunner runner, IHandoverStore store, IAuditLog audit, TimeProvider? time = null)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _time = time ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async Task<HandoverIntakeResult> SubmitAsync(ReaderSessionRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.HandoverSchemaId is not { } schemaId)
        {
            return new HandoverIntakeResult.Failed("Intake needs a hand-over schema; plain-text mode has no hand-over.");
        }

        var result = await _runner.RunAsync(request, ct);
        var now = _time.GetUtcNow();
        switch (result)
        {
            case ReaderSessionResult.Completed { Handover: { } accepted } done:
                {
                    var record = new HandoverRecord(
                        Guid.CreateVersion7(), done.SessionId, request.AgentId, schemaId, HandoverStatus.Accepted,
                        HandoverPayload.ToJson(accepted), done.SourceRefs, null, now);
                    await _store.SaveAsync(record, ct);
                    await AuditAsync("reader.handover.accepted", record, now, ct);
                    return new HandoverIntakeResult.Stored(record.HandoverId, record.Status, record.SourceRefs);
                }

            case ReaderSessionResult.Quarantined held:
                {
                    var q = held.State.Quarantine!;
                    var record = new HandoverRecord(
                        Guid.CreateVersion7(), held.SessionId, request.AgentId,
                        schemaId, HandoverStatus.Quarantined, "{}", held.SourceRefs, q, now);
                    await _store.SaveAsync(record, ct);
                    await AuditAsync("reader.handover.quarantined", record, now, ct);
                    return new HandoverIntakeResult.Stored(record.HandoverId, record.Status, record.SourceRefs);
                }

            case ReaderSessionResult.ModelFailed failed:
                return new HandoverIntakeResult.Failed(failed.Detail);
            case ReaderSessionResult.Refused refused:
                return new HandoverIntakeResult.Failed($"The reader session refused the request: {refused.Reason}.");
            default:
                return new HandoverIntakeResult.Failed("The reader session returned no hand-over.");
        }
    }

    private Task AuditAsync(string kind, HandoverRecord record, DateTimeOffset now, CancellationToken ct)
    {
        // Ids, schema and reject code only. Never payload or quarantine detail text.
        var payload = JsonSerializer.Serialize(
            new Dictionary<string, string?>
            {
                ["handover_id"] = record.HandoverId.ToString("D"),
                ["reader_session_id"] = record.ReaderSessionId.ToString("D"),
                ["schema_id"] = record.SchemaId,
                ["reject_code"] = record.Quarantine?.Code.ToString(),
            },
            HandoverAuditJson.Default.DictionaryStringString);
        return _audit.AppendAsync(new AuditEntry(now, "agent:" + record.ReaderAgentId, kind, payload), ct);
    }
}
