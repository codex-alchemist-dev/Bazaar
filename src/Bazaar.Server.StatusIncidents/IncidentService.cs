using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Core;

namespace Bazaar.Server.StatusIncidents;

/// <summary>
/// Incident and maintenance authoring (doc 77 section 6). Rules enforced here:
/// <list type="bullet">
/// <item>Only a <c>user</c> with <c>status.incident.publish</c> publishes. An agent, a service and the system principal never do,
/// except the policy path, which posts only unchanged templates and only when the operator turned it on.</item>
/// <item>An agent may only propose a draft, only when <c>statusincidents.agent.draft</c> is on. Its draft is marked agent-authored.</item>
/// <item>Under <c>statusincidents.publish.approval = owner</c> the doc 15 gate decides; an approval by an agent principal is never accepted.</item>
/// <item>Text is linted at authoring and again at publish. Published updates are immutable; a correction is a new update; redact replaces
/// the text with "[removed]" and keeps the original with its hash. Drafts are edited as new revisions.</item>
/// <item>Audit comes first: the entry is appended before state changes, and a failed append refuses the write.</item>
/// </list>
/// </summary>
public sealed partial class IncidentService(
    IStatusIncidentStore incidents,
    IStatusComponentStore components,
    IPublicTextLinter linter,
    IStatusOptionsProvider options,
    IStatusCapabilityChecker capabilities,
    IPublishApprovalGate gate,
    StatusAudit audit,
    TimeProvider clock,
    SnapshotPublisher? publisher = null) : IIncidentService
{
    private const int _maxReasonLength = 200;
    private static readonly Principal _policy = Principal.System("status-policy");

    public async ValueTask<IncidentResult> CreateDraftAsync(NewIncident request, Principal actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(actor);
        if (!await MayDraftAsync(actor, ct).ConfigureAwait(false))
        {
            return new IncidentResult(IncidentOutcome.Denied);
        }

        if (string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Message) || request.ComponentIds.Count == 0)
        {
            return new IncidentResult(IncidentOutcome.Invalid);
        }

        var names = await NamesAsync(request.ComponentIds, ct).ConfigureAwait(false);
        if (names is null)
        {
            return new IncidentResult(IncidentOutcome.Invalid);
        }

        var blocked = await CheckTextAsync([request.Title, request.Message], names, "authoring", actor, ct).ConfigureAwait(false);
        if (blocked is not null)
        {
            return blocked;
        }

        var now = clock.GetUtcNow();
        var id = Guid.NewGuid();
        await audit.AppendAsync(StatusAuditKinds.IncidentDraft, actor, new Dictionary<string, string>
        {
            ["incident"] = id.ToString("D"),
            ["origin"] = actor.Kind == PrincipalKind.Agent ? "agent" : "user",
        }, ct).ConfigureAwait(false);

        var incident = new StatusIncident(
            id, request.Title, IncidentPhase.Investigating, request.Impact, IncidentState.Draft,
            actor.Kind == PrincipalKind.Agent ? IncidentOrigin.Agent : IncidentOrigin.User,
            null, actor, now, null, null, [.. request.ComponentIds]);
        await incidents.SaveIncidentAsync(incident, ct).ConfigureAwait(false);
        await incidents.AppendUpdateAsync(NewUpdate(id, 1, 1, IncidentPhase.Investigating, request.Message, UpdateState.Draft, actor, now), ct).ConfigureAwait(false);
        return new IncidentResult(IncidentOutcome.Ok, incident);
    }

    public async ValueTask<IncidentResult> AddUpdateAsync(Guid incidentId, IncidentPhase phase, string message, Principal actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!await MayDraftAsync(actor, ct).ConfigureAwait(false))
        {
            return new IncidentResult(IncidentOutcome.Denied);
        }

        var incident = await incidents.GetIncidentAsync(incidentId, ct).ConfigureAwait(false);
        if (incident is null)
        {
            return new IncidentResult(IncidentOutcome.NotFound);
        }

        if (string.IsNullOrWhiteSpace(message) || incident.State is IncidentState.Retracted or IncidentState.Resolved)
        {
            return new IncidentResult(IncidentOutcome.Invalid);
        }

        var names = await NamesAsync(incident.ComponentIds, ct).ConfigureAwait(false);
        var blocked = await CheckTextAsync([message], names ?? [], "authoring", actor, ct).ConfigureAwait(false);
        if (blocked is not null)
        {
            return blocked;
        }

        var rows = await incidents.ListUpdatesAsync(incidentId, ct).ConfigureAwait(false);
        var seq = (rows.Count == 0 ? 0 : rows.Max(r => r.Seq)) + 1;
        await audit.AppendAsync(StatusAuditKinds.IncidentUpdate, actor, new Dictionary<string, string>
        {
            ["incident"] = incidentId.ToString("D"),
            ["seq"] = seq.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["op"] = "draft",
        }, ct).ConfigureAwait(false);
        await incidents.AppendUpdateAsync(NewUpdate(incidentId, seq, 1, phase, message, UpdateState.Draft, actor, clock.GetUtcNow()), ct).ConfigureAwait(false);
        return new IncidentResult(IncidentOutcome.Ok, incident);
    }

    public async ValueTask<IncidentResult> EditDraftUpdateAsync(Guid incidentId, int seq, string message, Principal actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!await MayDraftAsync(actor, ct).ConfigureAwait(false))
        {
            return new IncidentResult(IncidentOutcome.Denied);
        }

        var incident = await incidents.GetIncidentAsync(incidentId, ct).ConfigureAwait(false);
        if (incident is null)
        {
            return new IncidentResult(IncidentOutcome.NotFound);
        }

        var rows = await incidents.ListUpdatesAsync(incidentId, ct).ConfigureAwait(false);
        var latest = rows.Where(r => r.Seq == seq).OrderByDescending(r => r.Revision).FirstOrDefault();
        if (latest is null)
        {
            return new IncidentResult(IncidentOutcome.NotFound);
        }

        // A published or redacted update is immutable (doc 77 section 6.5): a correction is a new update.
        if (latest.State != UpdateState.Draft || string.IsNullOrWhiteSpace(message))
        {
            return new IncidentResult(IncidentOutcome.Invalid);
        }

        var names = await NamesAsync(incident.ComponentIds, ct).ConfigureAwait(false);
        var blocked = await CheckTextAsync([message], names ?? [], "authoring", actor, ct).ConfigureAwait(false);
        if (blocked is not null)
        {
            return blocked;
        }

        await audit.AppendAsync(StatusAuditKinds.IncidentUpdate, actor, new Dictionary<string, string>
        {
            ["incident"] = incidentId.ToString("D"),
            ["seq"] = seq.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["op"] = "edit",
        }, ct).ConfigureAwait(false);
        await incidents.AppendUpdateAsync(
            NewUpdate(incidentId, seq, latest.Revision + 1, latest.Phase, message, UpdateState.Draft, actor, clock.GetUtcNow()), ct).ConfigureAwait(false);
        return new IncidentResult(IncidentOutcome.Ok, incident);
    }

    public async ValueTask<IncidentResult> PublishAsync(Guid incidentId, Principal actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (actor.Kind != PrincipalKind.User || !await capabilities.HasAsync(actor, StatusCapabilities.IncidentPublish, ct).ConfigureAwait(false))
        {
            return new IncidentResult(IncidentOutcome.Denied);
        }

        var incident = await incidents.GetIncidentAsync(incidentId, ct).ConfigureAwait(false);
        if (incident is null)
        {
            return new IncidentResult(IncidentOutcome.NotFound);
        }

        var pending = await PendingDraftsAsync(incidentId, ct).ConfigureAwait(false);
        if (incident.State is IncidentState.Retracted or IncidentState.Resolved || pending.Count == 0)
        {
            return new IncidentResult(IncidentOutcome.Invalid);
        }

        if (await PreflightAsync(ct).ConfigureAwait(false) is { } unavailable)
        {
            return new IncidentResult(unavailable);
        }

        var names = await NamesAsync(incident.ComponentIds, ct).ConfigureAwait(false) ?? [];
        var blocked = await CheckTextAsync([incident.Title, .. pending.Select(p => p.Message)], names, "publish", actor, ct).ConfigureAwait(false);
        if (blocked is not null)
        {
            return blocked;
        }

        var denied = await ApproveAsync("incident.publish", actor, ContentHash([incident.Title, .. pending.Select(p => p.Message)]), ct).ConfigureAwait(false);
        if (denied is not null)
        {
            return denied;
        }

        return await CommitPublishAsync(incident, pending, actor, incident.State == IncidentState.Draft ? StatusAuditKinds.IncidentPublish : StatusAuditKinds.IncidentUpdate, ct)
            .ConfigureAwait(false);
    }

    public async ValueTask<IncidentResult> RedactAsync(Guid incidentId, int seq, string reason, Principal actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (actor.Kind != PrincipalKind.User || !await capabilities.HasAsync(actor, StatusCapabilities.IncidentPublish, ct).ConfigureAwait(false))
        {
            return new IncidentResult(IncidentOutcome.Denied);
        }

        if (string.IsNullOrWhiteSpace(reason) || reason.Length > _maxReasonLength)
        {
            return new IncidentResult(IncidentOutcome.Invalid);
        }

        var incident = await incidents.GetIncidentAsync(incidentId, ct).ConfigureAwait(false);
        if (incident is null)
        {
            return new IncidentResult(IncidentOutcome.NotFound);
        }

        var rows = await incidents.ListUpdatesAsync(incidentId, ct).ConfigureAwait(false);
        var published = rows.Where(r => r.Seq == seq && r.State == UpdateState.Published).OrderByDescending(r => r.Revision).FirstOrDefault();
        if (published is null)
        {
            return new IncidentResult(IncidentOutcome.Invalid);
        }

        await audit.AppendAsync(StatusAuditKinds.IncidentRedact, actor, new Dictionary<string, string>
        {
            ["incident"] = incidentId.ToString("D"),
            ["seq"] = seq.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["contentHash"] = published.ContentHash,
            ["reason"] = reason,
        }, ct).ConfigureAwait(false);
        await incidents.SetUpdateStateAsync(incidentId, seq, published.Revision, UpdateState.Redacted, ct).ConfigureAwait(false);
        await RepublishAsync(ct).ConfigureAwait(false);
        return new IncidentResult(IncidentOutcome.Ok, incident);
    }

    public async ValueTask<IncidentResult> CreateMaintenanceDraftAsync(NewMaintenance request, Principal actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(actor);
        if (actor.Kind != PrincipalKind.User || !await MayDraftAsync(actor, ct).ConfigureAwait(false))
        {
            return new IncidentResult(IncidentOutcome.Denied);
        }

        if (string.IsNullOrWhiteSpace(request.Title) || request.EndsAt <= request.StartsAt || request.ComponentIds.Count == 0
            || await NamesAsync(request.ComponentIds, ct).ConfigureAwait(false) is null
            || options.Current.FreeText == FreeTextMode.TemplatedOnly)
        {
            return new IncidentResult(IncidentOutcome.Invalid);
        }

        var blocked = await CheckTextAsync([request.Title], [], "authoring", actor, ct).ConfigureAwait(false);
        if (blocked is not null)
        {
            return blocked;
        }

        var id = Guid.NewGuid();
        await audit.AppendAsync(StatusAuditKinds.IncidentDraft, actor, new Dictionary<string, string>
        {
            ["maintenance"] = id.ToString("D"),
        }, ct).ConfigureAwait(false);
        var maintenance = new StatusMaintenance(id, request.Title, request.StartsAt, request.EndsAt, [.. request.ComponentIds], MaintenanceState.Draft, actor);
        await incidents.SaveMaintenanceAsync(maintenance, ct).ConfigureAwait(false);
        return new IncidentResult(IncidentOutcome.Ok, Maintenance: maintenance);
    }

    public async ValueTask<IncidentResult> PublishMaintenanceAsync(Guid maintenanceId, Principal actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (actor.Kind != PrincipalKind.User || !await capabilities.HasAsync(actor, StatusCapabilities.IncidentPublish, ct).ConfigureAwait(false))
        {
            return new IncidentResult(IncidentOutcome.Denied);
        }

        var maintenance = await incidents.GetMaintenanceAsync(maintenanceId, ct).ConfigureAwait(false);
        if (maintenance is null)
        {
            return new IncidentResult(IncidentOutcome.NotFound);
        }

        if (maintenance.State != MaintenanceState.Draft)
        {
            return new IncidentResult(IncidentOutcome.Invalid);
        }

        if (await PreflightAsync(ct).ConfigureAwait(false) is { } unavailable)
        {
            return new IncidentResult(unavailable);
        }

        var blocked = await CheckTextAsync([maintenance.Title], [], "publish", actor, ct).ConfigureAwait(false);
        if (blocked is not null)
        {
            return blocked;
        }

        var denied = await ApproveAsync("maintenance.publish", actor, ContentHash([maintenance.Title]), ct).ConfigureAwait(false);
        if (denied is not null)
        {
            return denied;
        }

        await audit.AppendAsync(StatusAuditKinds.MaintenancePublish, actor, new Dictionary<string, string>
        {
            ["maintenance"] = maintenanceId.ToString("D"),
        }, ct).ConfigureAwait(false);
        var published = maintenance with { State = MaintenanceState.Published };
        await incidents.SaveMaintenanceAsync(published, ct).ConfigureAwait(false);
        await RepublishAsync(ct).ConfigureAwait(false);
        return new IncidentResult(IncidentOutcome.Ok, Maintenance: published);
    }

    public async ValueTask<IncidentResult> SuggestDraftAsync(IncidentSuggestion suggestion, Principal actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        ArgumentNullException.ThrowIfNull(actor);
        if (actor.Kind != PrincipalKind.Service || !options.Current.KodoSuggest)
        {
            return new IncidentResult(IncidentOutcome.Denied);
        }

        var sources = await components.ListSourcesAsync(ct).ConfigureAwait(false);
        var mapped = sources
            .Where(s => s.SourceKind == ComponentSourceKinds.KodoCategory && suggestion.Categories.Contains(s.SourceRef, StringComparer.Ordinal))
            .Select(s => s.ComponentId)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
        var names = await NamesAsync(mapped, ct).ConfigureAwait(false);
        if (names is null || mapped.Count == 0)
        {
            return new IncidentResult(IncidentOutcome.Invalid);
        }

        // One Kodo incident gets at most one open public draft or incident (doc 77 section 6.2).
        var existing = (await incidents.ListIncidentsAsync(ct).ConfigureAwait(false))
            .FirstOrDefault(i => i.KodoIncidentRef is not null
                && (i.KodoIncidentRef == suggestion.KodoIncidentRef || i.KodoIncidentRef == suggestion.Fingerprint)
                && i.State is IncidentState.Draft or IncidentState.Published);

        if (existing is not null)
        {
            if (!suggestion.Resolved)
            {
                return new IncidentResult(IncidentOutcome.Ok, existing);
            }

            var rows = await incidents.ListUpdatesAsync(existing.Id, ct).ConfigureAwait(false);
            if (rows.Any(r => r.Phase == IncidentPhase.Resolved))
            {
                return new IncidentResult(IncidentOutcome.Ok, existing);
            }

            var seq = rows.Max(r => r.Seq) + 1;
            var text = IncidentTemplates.Resolved(names);
            var lintBlock = await CheckTextAsync([text], names, "authoring", actor, ct).ConfigureAwait(false);
            if (lintBlock is not null)
            {
                return lintBlock;
            }

            await audit.AppendAsync(StatusAuditKinds.IncidentSuggested, actor, new Dictionary<string, string>
            {
                ["incident"] = existing.Id.ToString("D"),
                ["op"] = "resolved",
            }, ct).ConfigureAwait(false);
            await incidents.AppendUpdateAsync(NewUpdate(existing.Id, seq, 1, IncidentPhase.Resolved, text, UpdateState.Draft, actor, clock.GetUtcNow()), ct).ConfigureAwait(false);
            return new IncidentResult(IncidentOutcome.Ok, existing);
        }

        if (suggestion.Resolved)
        {
            return new IncidentResult(IncidentOutcome.Ok);
        }

        var message = IncidentTemplates.Investigating(names);
        var blocked = await CheckTextAsync([IncidentTemplates.Title, message], names, "authoring", actor, ct).ConfigureAwait(false);
        if (blocked is not null)
        {
            return blocked;
        }

        var id = Guid.NewGuid();
        await audit.AppendAsync(StatusAuditKinds.IncidentSuggested, actor, new Dictionary<string, string>
        {
            ["incident"] = id.ToString("D"),
            ["op"] = "draft",
        }, ct).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var incident = new StatusIncident(
            id, IncidentTemplates.Title, IncidentPhase.Investigating, suggestion.Severity, IncidentState.Draft, IncidentOrigin.KodoSuggestion,
            suggestion.KodoIncidentRef, actor, now, null, null, mapped);
        await incidents.SaveIncidentAsync(incident, ct).ConfigureAwait(false);
        await incidents.AppendUpdateAsync(NewUpdate(id, 1, 1, IncidentPhase.Investigating, message, UpdateState.Draft, actor, now), ct).ConfigureAwait(false);
        return new IncidentResult(IncidentOutcome.Ok, incident);
    }

    public async ValueTask<IncidentResult> PolicyPublishAsync(Guid incidentId, CancellationToken ct)
    {
        var opts = options.Current;
        if (!opts.Enabled || !opts.PolicyAutoPublish)
        {
            return new IncidentResult(IncidentOutcome.Denied);
        }

        var incident = await incidents.GetIncidentAsync(incidentId, ct).ConfigureAwait(false);
        if (incident is null)
        {
            return new IncidentResult(IncidentOutcome.NotFound);
        }

        if (incident.Origin != IncidentOrigin.KodoSuggestion || incident.State is IncidentState.Retracted or IncidentState.Resolved)
        {
            return new IncidentResult(IncidentOutcome.Denied);
        }

        var now = clock.GetUtcNow();
        var pending = await PendingDraftsAsync(incidentId, ct).ConfigureAwait(false);
        var names = await NamesAsync(incident.ComponentIds, ct).ConfigureAwait(false) ?? [];

        // Only unchanged template text by the suggestion's own service principal, revision 1: nothing a person or agent wrote or edited.
        var untouched = pending.Count > 0 && pending.All(p =>
            p.Author.Kind == PrincipalKind.Service && p.Revision == 1 && IncidentTemplates.Matches(p.Message, names)
            && p.Phase is IncidentPhase.Investigating or IncidentPhase.Resolved);
        // The delay and the unhealthy-component rule gate the investigating notice; the templated resolved notice follows Kodo's exit at once.
        var investigating = pending.Any(p => p.Phase != IncidentPhase.Resolved);
        if (!untouched
            || (investigating && now - incident.CreatedAt < TimeSpan.FromMinutes(opts.PolicyAfterMinutes))
            || (investigating && !await ComponentsUnhealthyForAsync(incident, TimeSpan.FromMinutes(opts.PolicyAfterMinutes), now, ct).ConfigureAwait(false)))
        {
            return new IncidentResult(IncidentOutcome.Denied);
        }

        if (await PreflightAsync(ct).ConfigureAwait(false) is { } unavailable)
        {
            return new IncidentResult(unavailable);
        }

        var blocked = await CheckTextAsync([incident.Title, .. pending.Select(p => p.Message)], names, "publish", _policy, ct).ConfigureAwait(false);
        if (blocked is not null)
        {
            return blocked;
        }

        await audit.AppendAsync(StatusAuditKinds.PolicyPublish, _policy, new Dictionary<string, string>
        {
            ["incident"] = incidentId.ToString("D"),
            ["policyVersion"] = "1",
            ["rule"] = "kodo-incident-open-and-component-unhealthy",
        }, ct).ConfigureAwait(false);
        return await CommitPublishAsync(incident, pending, _policy, null, ct).ConfigureAwait(false);
    }

    public async ValueTask<IncidentOutcome> SetOverrideAsync(
        string componentId, ComponentState state, string reason, DateTimeOffset expiresAt, Principal actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (actor.Kind != PrincipalKind.User || !await capabilities.HasAsync(actor, StatusCapabilities.ComponentManage, ct).ConfigureAwait(false))
        {
            return IncidentOutcome.Denied;
        }

        var now = clock.GetUtcNow();
        var known = (await components.ListComponentsAsync(ct).ConfigureAwait(false)).Any(c => c.Id == componentId);
        if (!known || string.IsNullOrWhiteSpace(reason) || reason.Length > _maxReasonLength || expiresAt <= now)
        {
            return IncidentOutcome.Invalid;
        }

        await audit.AppendAsync(StatusAuditKinds.ComponentOverride, actor, new Dictionary<string, string>
        {
            ["component"] = componentId,
            ["state"] = SnapshotJson.StateName(state),
            ["expiresAt"] = SnapshotJson.Time(expiresAt),
            ["reason"] = reason,
        }, ct).ConfigureAwait(false);
        await components.AddOverrideAsync(new ComponentOverride(0, componentId, state, reason, actor, expiresAt, now), ct).ConfigureAwait(false);
        return IncidentOutcome.Ok;
    }

    public async ValueTask<IncidentOutcome> SetComponentAsync(
        StatusComponent component, IReadOnlyList<ComponentSource> sources, Principal actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(component);
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(actor);
        if (actor.Kind != PrincipalKind.User || !await capabilities.HasAsync(actor, StatusCapabilities.ComponentManage, ct).ConfigureAwait(false))
        {
            return IncidentOutcome.Denied;
        }

        if (!ComponentIdPattern().IsMatch(component.Id) || string.IsNullOrWhiteSpace(component.DisplayName)
            || sources.Any(s => s.ComponentId != component.Id || s.SourceKind is not (ComponentSourceKinds.KodoCategory or ComponentSourceKinds.Manual)))
        {
            return IncidentOutcome.Invalid;
        }

        var lint = await linter.LintAsync(component.DisplayName, ct).ConfigureAwait(false);
        if (!lint.Passed)
        {
            await AuditLintBlockedAsync("authoring", actor, lint, ct).ConfigureAwait(false);
            return IncidentOutcome.LintBlocked;
        }

        await audit.AppendAsync(StatusAuditKinds.ComponentSet, actor, new Dictionary<string, string>
        {
            ["component"] = component.Id,
            ["sources"] = sources.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
        }, ct).ConfigureAwait(false);
        await components.UpsertComponentAsync(component, sources, ct).ConfigureAwait(false);
        return IncidentOutcome.Ok;
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex ComponentIdPattern();

    private async ValueTask<IncidentResult> CommitPublishAsync(
        StatusIncident incident, IReadOnlyList<IncidentUpdate> pending, Principal actor, string? auditKind, CancellationToken ct)
    {
        if (auditKind is not null)
        {
            await audit.AppendAsync(auditKind, actor, new Dictionary<string, string>
            {
                ["incident"] = incident.Id.ToString("D"),
                ["updates"] = string.Join(",", pending.Select(p => p.Seq.ToString(System.Globalization.CultureInfo.InvariantCulture))),
            }, ct).ConfigureAwait(false);
        }

        var now = clock.GetUtcNow();
        foreach (var update in pending)
        {
            await incidents.SetUpdateStateAsync(incident.Id, update.Seq, update.Revision, UpdateState.Published, ct).ConfigureAwait(false);
        }

        var last = pending.OrderBy(p => p.Seq).Last();
        var resolved = pending.Any(p => p.Phase == IncidentPhase.Resolved);
        var next = incident with
        {
            Phase = last.Phase,
            State = resolved ? IncidentState.Resolved : IncidentState.Published,
            PublishedAt = incident.PublishedAt ?? now,
            ResolvedAt = resolved ? now : incident.ResolvedAt,
        };
        await incidents.SaveIncidentAsync(next, ct).ConfigureAwait(false);
        await RepublishAsync(ct).ConfigureAwait(false);
        return new IncidentResult(IncidentOutcome.Ok, next);
    }

    private async ValueTask RepublishAsync(CancellationToken ct)
    {
        if (publisher is not null)
        {
            // A sink or render failure never undoes the authoring step; the heartbeat retries (doc 77 section 7.3).
            _ = await publisher.PublishAsync(ct).ConfigureAwait(false);
        }
    }

    private async ValueTask<IncidentOutcome?> PreflightAsync(CancellationToken ct)
    {
        if (!options.Current.Enabled)
        {
            return IncidentOutcome.Unavailable;
        }

        return publisher is not null && await publisher.PreflightAsync(ct).ConfigureAwait(false) is not null ? IncidentOutcome.Unavailable : null;
    }

    private async ValueTask<IncidentResult?> ApproveAsync(string action, Principal actor, string contentHash, CancellationToken ct)
    {
        if (options.Current.PublishApproval == PublishApprovalMode.Capability)
        {
            return null;
        }

        var decision = await gate.RequestAsync(new PublishApprovalRequest(action, actor, contentHash), ct).ConfigureAwait(false);
        return decision.Outcome switch
        {
            ApprovalOutcome.Approved when decision.ApprovedBy is { Kind: not PrincipalKind.Agent } => null,
            ApprovalOutcome.Pending => new IncidentResult(IncidentOutcome.ApprovalPending),
            _ => new IncidentResult(IncidentOutcome.Denied),
        };
    }

    private async ValueTask<bool> MayDraftAsync(Principal actor, CancellationToken ct) => actor.Kind switch
    {
        PrincipalKind.User =>
            await capabilities.HasAsync(actor, StatusCapabilities.IncidentDraft, ct).ConfigureAwait(false)
            || await capabilities.HasAsync(actor, StatusCapabilities.IncidentPublish, ct).ConfigureAwait(false),
        PrincipalKind.Agent => options.Current.AgentDraft,
        _ => false,
    };

    private async ValueTask<IReadOnlyList<string>?> NamesAsync(IReadOnlyList<string> componentIds, CancellationToken ct)
    {
        var all = (await components.ListComponentsAsync(ct).ConfigureAwait(false)).Where(c => c.Enabled).ToDictionary(c => c.Id, c => c.DisplayName, StringComparer.Ordinal);
        return componentIds.All(all.ContainsKey) ? [.. componentIds.Select(i => all[i])] : null;
    }

    private async ValueTask<IncidentResult?> CheckTextAsync(
        IReadOnlyList<string> texts, IReadOnlyList<string> componentNames, string stage, Principal actor, CancellationToken ct)
    {
        if (options.Current.FreeText == FreeTextMode.TemplatedOnly && texts.Any(t => !IncidentTemplates.Matches(t, componentNames)))
        {
            return new IncidentResult(IncidentOutcome.Invalid);
        }

        var rules = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var text in texts)
        {
            var lint = await linter.LintAsync(text, ct).ConfigureAwait(false);
            foreach (var v in lint.Violations)
            {
                rules.Add(v.Rule);
            }

            if (!lint.Passed && lint.Violations.Count == 0)
            {
                rules.Add(LintRules.DenySetUnavailable);
            }
        }

        if (rules.Count == 0)
        {
            return null;
        }

        await audit.AppendAsync(StatusAuditKinds.LintBlocked, actor, new Dictionary<string, string>
        {
            ["stage"] = stage,
            ["rules"] = string.Join(",", rules),
        }, ct).ConfigureAwait(false);
        return new IncidentResult(IncidentOutcome.LintBlocked, Rules: [.. rules]);
    }

    private ValueTask AuditLintBlockedAsync(string stage, Principal actor, LintResult lint, CancellationToken ct) =>
        audit.AppendAsync(StatusAuditKinds.LintBlocked, actor, new Dictionary<string, string>
        {
            ["stage"] = stage,
            ["rules"] = string.Join(",", lint.Violations.Select(v => v.Rule).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)),
        }, ct);

    private async ValueTask<IReadOnlyList<IncidentUpdate>> PendingDraftsAsync(Guid incidentId, CancellationToken ct)
    {
        var rows = await incidents.ListUpdatesAsync(incidentId, ct).ConfigureAwait(false);
        return [.. rows.GroupBy(r => r.Seq).Select(g => g.OrderByDescending(r => r.Revision).First()).Where(r => r.State == UpdateState.Draft).OrderBy(r => r.Seq)];
    }

    /// <summary>At least one mapped component has been degraded or in outage for every sample of the whole delay window (doc 77 section 6.3).</summary>
    private async ValueTask<bool> ComponentsUnhealthyForAsync(StatusIncident incident, TimeSpan span, DateTimeOffset now, CancellationToken ct)
    {
        var samples = await components.ListSamplesAsync(now - span, ct).ConfigureAwait(false);
        foreach (var id in incident.ComponentIds)
        {
            var mine = samples.Where(s => s.ComponentId == id).OrderBy(s => s.Bucket).ToList();
            if (mine.Count > 0 && mine[0].Bucket <= now - span + TimeSpan.FromMinutes(1)
                && mine.All(s => s.State is ComponentState.Degraded or ComponentState.Outage))
            {
                return true;
            }
        }

        return false;
    }

    private static IncidentUpdate NewUpdate(
        Guid incidentId, int seq, int revision, IncidentPhase phase, string message, UpdateState state, Principal author, DateTimeOffset at) =>
        new(incidentId, seq, revision, phase, message, state, author, at, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(message))));

    private static string ContentHash(IEnumerable<string> texts) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', texts))));
}
