using System.Text.Json;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.Taint;

namespace Bazaar.Server.ReaderSessions;

/// <summary>
/// The only path from a reader's output to an actor (doc 15). It delivers an accepted row after validating the stored payload again,
/// renders it with <see cref="ActorInputBuilder"/>, and reports a clean taint. A quarantined or released row never delivers.
/// </summary>
public sealed class ActorHandoverDelivery : IActorHandoverDelivery
{
    private readonly IHandoverStore _store;
    private readonly IHandoverValidator _validator;
    private readonly IAuditLog _audit;
    private readonly TimeProvider _time;

    public ActorHandoverDelivery(IHandoverStore store, IHandoverValidator validator, IAuditLog audit, TimeProvider? time = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _time = time ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async Task<ActorHandoverDeliveryResult> DeliverAsync(Guid handoverId, string actorAgentId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(actorAgentId))
        {
            return new ActorHandoverDeliveryResult.Refused(handoverId, HandoverDeliveryRefusal.MissingAgent);
        }

        var row = await _store.GetAsync(handoverId, ct);
        if (row is null)
        {
            return new ActorHandoverDeliveryResult.Refused(handoverId, HandoverDeliveryRefusal.NotFound);
        }

        if (!string.Equals(row.ReaderAgentId, actorAgentId, StringComparison.Ordinal))
        {
            return await RefuseAsync(row, actorAgentId, HandoverDeliveryRefusal.WrongRecipient, ct);
        }

        if (row.Status != HandoverStatus.Accepted)
        {
            return await RefuseAsync(row, actorAgentId, HandoverDeliveryRefusal.NotAccepted, ct);
        }

        JsonElement payload;
        try
        {
            using var document = JsonDocument.Parse(row.PayloadJson);
            payload = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return await RefuseAsync(row, actorAgentId, HandoverDeliveryRefusal.PayloadInvalid, ct);
        }

        var result = _validator.Validate(row.SchemaId, payload);
        if (result is HandoverResult.Rejected rejected)
        {
            var reason = rejected.Code == HandoverRejectCode.UnknownSchema
                ? HandoverDeliveryRefusal.SchemaUnavailable
                : HandoverDeliveryRefusal.PayloadInvalid;
            return await RefuseAsync(row, actorAgentId, reason, ct);
        }

        var accepted = ((HandoverResult.Accepted)result).Handover.WithLineage(row.SourceRefs.IsDefaultOrEmpty ? [row.ReaderSessionId] : row.SourceRefs);
        var text = ActorInputBuilder.Build(accepted);
        await _store.MarkDeliveredAsync(row.HandoverId, _time.GetUtcNow(), ct);
        await AuditAsync("reader.handover.delivered", row, actorAgentId, null, ct);
        return new ActorHandoverDeliveryResult.Delivered(row.HandoverId, row.SchemaId, text, accepted.DerivedFrom, SessionTaint.Clean);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ActorHandoverDeliveryResult.Delivered>> DeliverPendingAsync(string actorAgentId, int limit, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actorAgentId);
        var rows = await _store.ListUndeliveredAsync(actorAgentId, limit, ct);
        var delivered = new List<ActorHandoverDeliveryResult.Delivered>();
        foreach (var row in rows)
        {
            if (await DeliverAsync(row.HandoverId, actorAgentId, ct) is ActorHandoverDeliveryResult.Delivered ok)
            {
                delivered.Add(ok);
            }
        }

        return delivered;
    }

    private async Task<ActorHandoverDeliveryResult> RefuseAsync(HandoverRecord row, string actor, HandoverDeliveryRefusal reason, CancellationToken ct)
    {
        await AuditAsync("reader.handover.refused", row, actor, reason.ToString(), ct);
        return new ActorHandoverDeliveryResult.Refused(row.HandoverId, reason);
    }

    private Task AuditAsync(string kind, HandoverRecord row, string actor, string? reason, CancellationToken ct)
    {
        var payload = JsonSerializer.Serialize(
            new Dictionary<string, string?>
            {
                ["handover_id"] = row.HandoverId.ToString("D"),
                ["schema_id"] = row.SchemaId,
                ["reason"] = reason,
            },
            HandoverAuditJson.Default.DictionaryStringString);
        return _audit.AppendAsync(new AuditEntry(_time.GetUtcNow(), "agent:" + actor, kind, payload), ct);
    }
}
