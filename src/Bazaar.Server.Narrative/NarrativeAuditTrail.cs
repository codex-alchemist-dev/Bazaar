using System.Text.Json;
using Bazaar.Server.Security.Audit;
using Cdax.Core;

namespace Bazaar.Server.Narrative;

/// <summary>The audit kinds of the narrative module (doc 76 section 8.4).</summary>
public static class NarrativeAuditKinds
{
    /// <summary>The track was turned on.</summary>
    public const string Enabled = "narrative.enabled";

    /// <summary>The track was turned off.</summary>
    public const string Disabled = "narrative.disabled";

    /// <summary>The retention window changed (shortening it removes history, so it is always recorded).</summary>
    public const string RetentionChanged = "narrative.retention.changed";
}

/// <summary>
/// Writes the three narrative audit events, each with the acting <see cref="Principal"/> (doc 76 section 8.4). The settings flow calls it
/// when <c>narrative.enabled</c> or <c>narrative.retention_days</c> changes. Narrative lines are never audited one by one: the audit
/// log is evidence of the change itself, and a line only cites it.
/// </summary>
public sealed class NarrativeAuditTrail(IAuditLog log, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>Records that the track was turned on.</summary>
    public Task EnabledAsync(Principal actor, CancellationToken ct) => AppendAsync(NarrativeAuditKinds.Enabled, actor, _ => { }, ct);

    /// <summary>Records that the track was turned off.</summary>
    public Task DisabledAsync(Principal actor, CancellationToken ct) => AppendAsync(NarrativeAuditKinds.Disabled, actor, _ => { }, ct);

    /// <summary>Records a retention change; 0 means no limit.</summary>
    public Task RetentionChangedAsync(Principal actor, int oldDays, int newDays, CancellationToken ct) =>
        AppendAsync(NarrativeAuditKinds.RetentionChanged, actor, w =>
        {
            w.WriteNumber("old_days", oldDays);
            w.WriteNumber("new_days", newDays);
        }, ct);

    private Task AppendAsync(string kind, Principal actor, Action<Utf8JsonWriter> fields, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            fields(writer);
            writer.WriteEndObject();
        }

        return log.AppendAsync(new AuditEntry(_clock.GetUtcNow(), actor.ToString(), kind, System.Text.Encoding.UTF8.GetString(stream.ToArray())), ct);
    }
}
