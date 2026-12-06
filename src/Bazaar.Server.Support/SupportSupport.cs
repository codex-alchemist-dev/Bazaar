using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Support.Abstractions;
using Cdax.Core;

namespace Bazaar.Server.Support;

/// <summary>The audit kinds of the module (doc 77 section 14).</summary>
public static class SupportAuditKinds
{
    public const string TicketCreate = "support.ticket.create";
    public const string Message = "support.ticket.message";
    public const string Status = "support.ticket.status";
    public const string Assign = "support.ticket.assign";
    public const string Reassign = "support.ticket.reassign";
    public const string Link = "support.ticket.link";
    public const string AutoClose = "support.ticket.autoclose";
    public const string ReadDenied = "support.read.denied";
    public const string AgentFile = "support.agent.file";
    public const string ReasonResolve = "support.reason.resolve";
}

/// <summary>
/// Writes audit entries with the <see cref="Principal"/> text form as <c>actor</c>. Payloads hold ids, kinds and hashes, never bodies
/// or secrets. Callers append before they change state and let a failure propagate, so a write whose audit append fails is refused.
/// </summary>
public sealed class SupportAudit(IAuditLog log, TimeProvider clock)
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

    /// <summary>A short, stable fingerprint for a value that should not be written to the audit log in full.</summary>
    public static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..16];
}

/// <summary>
/// The counters of doc 77 section 9.8. They carry no ticket or agent ids (doc 46 section 15.4 cardinality rule). The metrics pipeline
/// of doc 23 reads <see cref="Snapshot"/>.
/// </summary>
public sealed class SupportCounters
{
    public const string Created = "created";
    public const string Assigned = "assigned";
    public const string Reassigned = "reassigned";
    public const string Resolved = "resolved";
    public const string Closed = "closed";
    public const string Reopened = "reopened";
    public const string AutoClosed = "auto_closed";
    public const string InvalidTransitions = "invalid_transitions";
    public const string DeniedByRole = "denied_by_role";
    public const string DeniedByOwnership = "denied_by_ownership";
    public const string ReasonRefsResolved = "reason_refs_resolved";
    public const string ReasonRefsUnresolvable = "reason_refs_unresolvable";

    private readonly ConcurrentDictionary<string, long> _values = new(StringComparer.Ordinal);

    public void Increment(string name, long by = 1) => _values.AddOrUpdate(name, by, (_, v) => v + by);

    public long Get(string name) => _values.TryGetValue(name, out var v) ? v : 0;

    public IReadOnlyDictionary<string, long> Snapshot() => new Dictionary<string, long>(_values, StringComparer.Ordinal);
}

/// <summary>The legal ticket transitions (doc 77 section 9.1). Pure logic with no state.</summary>
public static class TicketLifecycle
{
    /// <summary>
    /// Open to in progress, resolved or closed; in progress to resolved or closed; resolved back to in progress (the reply "that did not
    /// fix it") or to closed; closed is terminal.
    /// </summary>
    public static bool CanTransition(TicketStatus from, TicketStatus to) => (from, to) switch
    {
        (TicketStatus.Open, TicketStatus.InProgress or TicketStatus.Resolved or TicketStatus.Closed) => true,
        (TicketStatus.InProgress, TicketStatus.Resolved or TicketStatus.Closed) => true,
        (TicketStatus.Resolved, TicketStatus.InProgress or TicketStatus.Closed) => true,
        _ => false,
    };

    public static bool IsTerminal(TicketStatus status) => status == TicketStatus.Closed;

    /// <summary>Counts toward the open-ticket quotas. A resolved ticket is waiting to close, so it does not.</summary>
    public static IReadOnlyCollection<TicketStatus> CountsTowardQuota { get; } = [TicketStatus.Open, TicketStatus.InProgress];
}

/// <summary>A stable fingerprint of a subject for agent de-duplication: case, spacing and Unicode form do not matter.</summary>
public static class SubjectFingerprint
{
    public static string Of(string subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        var normalised = subject.Normalize(NormalizationForm.FormKC).ToLower(CultureInfo.InvariantCulture);
        var collapsed = string.Join(' ', normalised.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(collapsed)));
    }
}

/// <summary>What a principal may see and do, from its kind and capabilities. Agents, services and system principals are never staff.</summary>
internal readonly record struct SupportRole(bool IsStaff, bool CanViewAll, bool CanReassign, bool CanFile);

/// <summary>Derives a <see cref="SupportRole"/> from the capability checker.</summary>
internal sealed class SupportAccess(ISupportCapabilityChecker caps)
{
    public async ValueTask<SupportRole> RoleOfAsync(Principal who, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(who);
        if (who.Kind != PrincipalKind.User)
        {
            return new SupportRole(false, false, false, false);
        }

        var staff = await caps.HasAsync(who, SupportCapabilities.Staff, ct).ConfigureAwait(false);
        var viewAll = staff || await caps.HasAsync(who, SupportCapabilities.ViewAll, ct).ConfigureAwait(false);
        var reassign = staff && await caps.HasAsync(who, SupportCapabilities.Reassign, ct).ConfigureAwait(false);
        var file = await caps.HasAsync(who, SupportCapabilities.File, ct).ConfigureAwait(false);
        return new SupportRole(staff, viewAll, reassign, file);
    }
}
