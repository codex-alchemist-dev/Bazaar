using System.Text.Json.Nodes;
using Bazaar.Server.Security.Audit;
using Cdax.Core;

namespace Bazaar.Server.StatusIncidents;

/// <summary>The audit kinds of the module (doc 77 section 14).</summary>
public static class StatusAuditKinds
{
    public const string ComponentSet = "status.component.set";
    public const string ComponentOverride = "status.component.override";
    public const string IncidentDraft = "status.incident.draft";
    public const string IncidentSuggested = "status.incident.suggested";
    public const string IncidentPublish = "status.incident.publish";
    public const string IncidentUpdate = "status.incident.update";
    public const string IncidentRedact = "status.incident.redact";
    public const string MaintenancePublish = "status.maintenance.publish";
    public const string SinkEnable = "status.sink.enable";
    public const string SinkPublish = "status.sink.publish";
    public const string SinkFailed = "status.sink.failed";
    public const string LintBlocked = "status.lint.blocked";
    public const string PolicyPublish = "status.policy.publish";
}

/// <summary>
/// Writes audit entries with the <see cref="Principal"/> text form as <c>actor</c>. Payloads hold ids, kinds, rule names and hashes,
/// never bodies or secrets. A write whose audit append fails is refused: callers append before they change state, and let the
/// exception propagate (doc 77 section 14).
/// </summary>
public sealed class StatusAudit(IAuditLog log, TimeProvider clock)
{
    public async ValueTask AppendAsync(string kind, Principal actor, IReadOnlyDictionary<string, string> payload, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var json = new JsonObject();
        foreach (var (key, value) in payload.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            json[key] = value;
        }

        await log.AppendAsync(new AuditEntry(clock.GetUtcNow(), actor.ToString(), kind, json.ToJsonString()), ct).ConfigureAwait(false);
    }
}
