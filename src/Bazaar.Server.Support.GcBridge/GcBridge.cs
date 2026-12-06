using System.Text.Json.Nodes;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Support.Abstractions;
using Cdax.Settings;

namespace Bazaar.Server.Support.GcBridge;

/// <summary>The <c>support.gc_bridge.gc_id</c> row (doc 77 section 15). Empty means unset: the bridge writes nothing.</summary>
public static class GcBridgeSettings
{
    public const string GcIdName = "support.gc_bridge.gc_id";

    public static readonly SettingKey<string> GcId = new(
        GcIdName, string.Empty, SettingScope.Install, SettingRole.Operator,
        "The group chat that mirrors ticket events (opened, assigned, resolved) as system events carrying the ticket id and subject only. Empty turns the mirror off.",
        validate: v => v.Length == 0 || Guid.TryParseExact(v, "D", out _) ? null : "must be empty or a GC id in the form 00000000-0000-0000-0000-000000000000.");
}

/// <summary>Where mirrored events go. Null means no GC is chosen, and the bridge writes nothing (fail closed).</summary>
public interface IGcBridgeTarget
{
    Task<Guid?> ResolveAsync(CancellationToken ct);
}

/// <summary>Reads the chosen GC from the settings registry. With no store bound, or an unreadable or invalid value, there is no target.</summary>
public sealed class SettingsGcBridgeTarget(ISettingStore? settings = null) : IGcBridgeTarget
{
    public async Task<Guid?> ResolveAsync(CancellationToken ct)
    {
        if (settings is null)
        {
            return null;
        }

        try
        {
            var text = await settings.GetAsync(GcBridgeSettings.GcId, cancellationToken: ct).ConfigureAwait(false);
            return Guid.TryParseExact(text, "D", out var id) && id != Guid.Empty ? id : null;
        }
        catch (InvalidSettingValueException)
        {
            return null;
        }
    }
}

/// <summary>
/// Mirrors ticket events into one chosen GC as <c>system</c> events (doc 77 section 9.6), so that events serve GCs and a ticket queue never
/// becomes a second coordination system. The payload is the ticket id, the event kind, the status and the subject, never message bodies.
/// The subject is typed by a person or an agent, so the event is marked tainted at write (doc 15). The write is best effort: a missing
/// GC, an archived GC or a failed append never undoes a ticket change (the support service treats sinks that way too), and with no GC
/// chosen nothing is written at all.
/// </summary>
public sealed class GcBridgeEventSink(IGcBridgeTarget target, IGcLogWriter writer) : ISupportEventSink
{
    /// <summary>The system author of mirrored events, the same one the GC module uses for its own system events.</summary>
    public static readonly Guid SystemAuthorId = Guid.Empty;

    /// <summary>The payload <c>type</c> of a mirrored event.</summary>
    public const string PayloadType = "support_ticket";

    private long _written;
    private long _skipped;
    private long _failed;

    /// <summary>Events written to the GC.</summary>
    public long Written => Interlocked.Read(ref _written);

    /// <summary>Events dropped because no GC is chosen.</summary>
    public long Skipped => Interlocked.Read(ref _skipped);

    /// <summary>Events whose append failed.</summary>
    public long Failed => Interlocked.Read(ref _failed);

    public async ValueTask OnEventAsync(SupportEvent e, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (!Mirrored(e.Kind))
        {
            return;
        }

        var gcId = await target.ResolveAsync(ct).ConfigureAwait(false);
        if (gcId is not { } gc)
        {
            Interlocked.Increment(ref _skipped);
            return;
        }

        var payload = new JsonObject
        {
            ["type"] = PayloadType,
            ["event"] = EventName(e.Kind),
            ["ticket"] = e.Ticket.Value,
            ["status"] = StatusName(e.Status),
            ["subject"] = e.Subject,
        };

        // One event per ticket, kind and moment: a replay of the same support event returns the first GC event.
        var request = new AppendRequest(gc, GcEventKinds.System, AuthorKind.System, SystemAuthorId, SourceTrust.System,
            $"support:{e.Ticket.Value}:{EventName(e.Kind)}:{e.At.UtcTicks}")
        {
            PayloadJson = payload.ToJsonString(),
            TaintedAtWrite = true,
        };
        try
        {
            _ = await writer.AppendAsync(request, ct).ConfigureAwait(false);
            Interlocked.Increment(ref _written);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Interlocked.Increment(ref _failed);
        }
    }

    /// <summary>Opened, assigned, reassigned, status changes and auto-close are mirrored. Message and link events are not: a message is content and a link adds nothing a reader of the GC needs.</summary>
    public static bool Mirrored(SupportEventKind kind) =>
        kind is SupportEventKind.Opened or SupportEventKind.Assigned or SupportEventKind.Reassigned
            or SupportEventKind.StatusChanged or SupportEventKind.AutoClosed;

    private static string EventName(SupportEventKind kind) => kind switch
    {
        SupportEventKind.Opened => "opened",
        SupportEventKind.Assigned => "assigned",
        SupportEventKind.Reassigned => "reassigned",
        SupportEventKind.StatusChanged => "status_changed",
        SupportEventKind.AutoClosed => "auto_closed",
        _ => "other",
    };

    private static string StatusName(TicketStatus status) => status switch
    {
        TicketStatus.Open => "open",
        TicketStatus.InProgress => "in_progress",
        TicketStatus.Resolved => "resolved",
        TicketStatus.Closed => "closed",
        _ => "unknown",
    };
}
