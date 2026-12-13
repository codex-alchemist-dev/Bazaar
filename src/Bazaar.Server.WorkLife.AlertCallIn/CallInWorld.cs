using System.Text;
using System.Text.Json;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.Alerts;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.GcPing;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Setup.FirstRun;

namespace Bazaar.Server.WorkLife.AlertCallIn;

/// <summary>The production <see cref="ICallInWorld"/> over the Alerts store, the agent ports, the work-life reader and cover resolver, and the GC and audit sinks.</summary>
public sealed class CallInWorld(
    IAlertStore alerts,
    IAgentStore agents,
    IAgentDirectoryReader directory,
    IInboxStore inbox,
    ILeaseStore leases,
    IAgentAvailabilityReader ownAvailability,
    CallInOptions options,
    TimeProvider time,
    ICoverResolver? cover = null,
    IGcLogWriter? gc = null,
    IGeneralGcReader? general = null,
    IAuditLog? audit = null,
    IGcPinger? pinger = null) : ICallInWorld
{
    /// <summary>The system author of call-in lines.</summary>
    public static readonly Guid SystemAuthorId = Guid.Parse("00000000-0000-7000-8000-0000000009c1");

    private static readonly HashSet<string> _repeatKinds = new(StringComparer.Ordinal) { "opened", "raised", "escalated", "reminder" };

    /// <summary>The audit kind of a call-in note.</summary>
    public const string AuditKindPrefix = "work_life.callin.";

    /// <summary>The source ref of the wake for an alert.</summary>
    public static string SourceRef(Guid alertId, int ordinal = 1) => ordinal <= 1 ? $"alert:{alertId:N}" : $"alert:{alertId:N}:{ordinal}";

    /// <inheritdoc />
    public async Task<IReadOnlyList<RedAlertFacts>> ListRedAlertsAsync(CancellationToken ct)
    {
        var result = new List<RedAlertFacts>();
        foreach (var a in await alerts.ListLiveAsync(500, ct).ConfigureAwait(false))
        {
            if (string.Equals(a.TierKey, options.TierKey, StringComparison.Ordinal) && a.State == AlertState.Open)
            {
                result.Add(await FactsAsync(a, ct).ConfigureAwait(false));
            }
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<RedAlertFacts?> GetAlertAsync(Guid alertId, CancellationToken ct) =>
        await alerts.GetAsync(alertId, ct).ConfigureAwait(false) is { } a ? await FactsAsync(a, ct).ConfigureAwait(false) : null;

    private async Task<RedAlertFacts> FactsAsync(AlertRecord a, CancellationToken ct)
    {
        var events = await alerts.ListEventsAsync(a.AlertId, ct).ConfigureAwait(false);
        var times = events.Where(e => _repeatKinds.Contains(e.Kind)).Select(e => e.At).ToList();
        return new RedAlertFacts(
            a.AlertId, a.Kind, Guid.TryParse(a.SubjectOwnerId, out var g) ? g : null, a.OwningRole, times,
            a.State == AlertState.Open && string.Equals(a.TierKey, options.TierKey, StringComparison.Ordinal));
    }

    private ValueTask<AgentWakeAvailability> OwnAsync(Guid agentId, CancellationToken ct) =>
        ownAvailability is IAgentOwnAvailability own ? own.GetOwnAsync(agentId, ct) : ownAvailability.GetAsync(agentId, ct);

    /// <inheritdoc />
    public async Task<Guid?> AgentForRoleAsync(string role, CancellationToken ct) =>
        (await directory.ListActiveAgentsAsync(ct).ConfigureAwait(false))
            .Where(l => string.Equals(l.Role, role, StringComparison.OrdinalIgnoreCase)).OrderBy(l => l.AgentId).Select(l => (Guid?)l.AgentId).FirstOrDefault();

    /// <inheritdoc />
    public async Task<CallInAgent?> GetAgentAsync(Guid agentId, CancellationToken ct)
    {
        if (await agents.GetAsync(agentId, ct).ConfigureAwait(false) is not { } a)
        {
            return null;
        }

        var now = await OwnAsync(agentId, ct).ConfigureAwait(false);
        return new CallInAgent(agentId, a.State == AgentState.Retired, !now.CanWake && string.Equals(now.Reason, "on vacation", StringComparison.Ordinal));
    }

    /// <inheritdoc />
    public async Task<Guid?> CoverOfAsync(Guid agentId, CancellationToken ct) =>
        cover is null ? null : await cover.ResolveCoverAsync(agentId, ct).ConfigureAwait(false);

    /// <inheritdoc />
    public Task<bool> EnqueueWakeAsync(Guid agentId, Guid alertId, CancellationToken ct, int ordinal = 1) =>
        inbox.EnqueueAsync(new InboxEnqueue(agentId, InboxKind.AlertCallIn, (short)InboxPriority.Rank(InboxKind.AlertCallIn), SourceRef: SourceRef(alertId, ordinal)), ct);

    /// <inheritdoc />
    public async Task<bool> IsWakePendingAsync(Guid agentId, Guid alertId, CancellationToken ct, int ordinal = 1) =>
        (await inbox.PeekDueAsync(agentId, 100, ct).ConfigureAwait(false)).Any(r => r.Kind == InboxKind.AlertCallIn && r.SourceRef == SourceRef(alertId, ordinal));

    /// <inheritdoc />
    public async Task<bool> HasLiveTurnAsync(Guid agentId, CancellationToken ct) =>
        await leases.GetAsync(agentId, ct).ConfigureAwait(false) is { } l && l.ExpiresAt > time.GetUtcNow();

    /// <inheritdoc />
    public async Task ClockInAsync(Guid agentId, CancellationToken ct) =>
        await agents.SetStateAsync(agentId, AgentState.Resting, AgentState.Active, ct).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task ClockOutAsync(Guid agentId, CancellationToken ct)
    {
        // The registry no longer overrides, so this answers from the agent's own schedule.
        var own = await OwnAsync(agentId, ct).ConfigureAwait(false);
        if (!own.CanWake && !own.Draining)
        {
            await agents.SetStateAsync(agentId, AgentState.Active, AgentState.Resting, ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task RecordAsync(CallInNote note, CancellationToken ct)
    {
        var payload = JsonSerializer.Serialize(new Dictionary<string, string?>
        {
            ["alert_id"] = note.AlertId.ToString("D"),
            ["agent_id"] = note.AgentId?.ToString("D"),
            ["reason"] = note.Reason,
        });
        if (audit is not null)
        {
            await audit.AppendAsync(new AuditEntry(time.GetUtcNow(), "work-life", AuditKindPrefix + note.Kind, payload), ct).ConfigureAwait(false);
        }

        if (gc is not null && general is not null && await general.GetGeneralGcIdAsync(ct).ConfigureAwait(false) is { } gcId)
        {
            var request = new AppendRequest(gcId, GcEventKinds.System, AuthorKind.System, SystemAuthorId, SourceTrust.System,
                $"callin:{note.AlertId:N}:{note.Kind}:{time.GetUtcNow().UtcTicks}")
            {
                PayloadJson = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Dictionary<string, string?>
                {
                    ["kind"] = "work_life.callin." + note.Kind,
                    ["alert_id"] = note.AlertId.ToString("D"),
                    ["agent_id"] = note.AgentId?.ToString("D"),
                    ["reason"] = note.Reason,
                }))),
            };
            await gc.AppendAsync(request, ct).ConfigureAwait(false);
        }

        // Owner ruling 2026-12-12: GCs are visual. The line above is a payload-only system event; the call-in and the refusal are also one real message in the
        // General GC, authored by the system principal. It names the agent without mentioning them (the inbox item is the wake; a mention would wake them twice).
        if (pinger is not null && general is not null && note.AgentId is { } agentId && note.Kind is "called_in" or "skipped"
            && await general.GetGeneralGcIdAsync(ct).ConfigureAwait(false) is { } generalId)
        {
            var name = (await agents.GetListingAsync(agentId, ct).ConfigureAwait(false))?.Name ?? "an agent";
            var kind = (await alerts.GetAsync(note.AlertId, ct).ConfigureAwait(false))?.Kind ?? "alert";
            var text = note.Kind == "called_in"
                ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Red alert {kind} (alert {note.AlertId:D}) was raised again and nobody answered it, so {name} is called in outside their shift ({note.Reason}, call-in {note.Ordinal} of 2).{(note.Ordinal >= 2 ? " This is the last call-in for this alert; if it stays unanswered it needs a person." : string.Empty)}")
                : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Red alert {kind} (alert {note.AlertId:D}) is still unanswered and nobody else can be called in ({note.Reason}); it needs a person.");
            await pinger.PostAsync(generalId, agentId, $"callin:{note.AlertId:N}:{note.Kind}:{note.Ordinal}", [PingPart.Text(text)], ct).ConfigureAwait(false);
        }
    }
}
