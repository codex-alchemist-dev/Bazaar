using System.Text;
using System.Text.Json;
using Bazaar.Server.Security.Audit;
using Cdax.Core;

namespace Bazaar.Server.ResourceLedger;

/// <summary>
/// The audit kinds this module writes (doc 74 section 11). Routine grants and releases are not audited: they are counted and kept in
/// <c>resource_lease</c> for the retention window, so the hash-chained audit log does not fill with heartbeat noise (doc 74 section 11,
/// open question 3). <see cref="LeaseGranted"/> exists for a deployment that decides to audit them.
/// </summary>
public static class LedgerAuditKinds
{
    /// <summary>A lease was granted. Not written for routine grants.</summary>
    public const string LeaseGranted = "ledger.lease.granted";

    /// <summary>A reserve was rejected.</summary>
    public const string LeaseRejected = "ledger.lease.rejected";

    /// <summary>A lease expired.</summary>
    public const string LeaseExpired = "ledger.lease.expired";

    /// <summary>An owner-gated force release.</summary>
    public const string LeaseForceReleased = "ledger.lease.force_released";

    /// <summary>A pool capacity changed.</summary>
    public const string PoolCapacityChanged = "ledger.pool.capacity_changed";

    /// <summary>An unconfirmed lease lapsed while its holder may still be alive.</summary>
    public const string OrphanSuspected = "ledger.orphan.suspected";

    /// <summary>A capability check found drift.</summary>
    public const string CapabilityDriftDetected = "capability.drift.detected";
}

/// <summary>One audit entry waiting to be written outside the ledger's lock.</summary>
internal sealed record PendingAudit(Principal Actor, string Kind, Action<Utf8JsonWriter> Fields);

/// <summary>Writes audit entries. A missing log writes nothing.</summary>
internal sealed class LedgerAudit(IAuditLog? log, TimeProvider clock)
{
    public static Principal SystemActor { get; } = Principal.System("resource-ledger");

    public async Task WriteAsync(PendingAudit entry, CancellationToken ct)
    {
        if (log is null)
        {
            return;
        }

        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            entry.Fields(w);
            w.WriteEndObject();
        }

        await log.AppendAsync(new AuditEntry(clock.GetUtcNow(), entry.Actor.ToString(), entry.Kind, Encoding.UTF8.GetString(stream.ToArray())), ct).ConfigureAwait(false);
    }
}
