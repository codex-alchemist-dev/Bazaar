using Cdax.Core;

namespace Bazaar.Server.StatusIncidents.Abstractions;

/// <summary>Result code of an authoring call. Errors are data at module boundaries (doc 77 section 14).</summary>
public enum IncidentOutcome
{
    Ok,

    /// <summary>The actor lacks the capability, or its principal kind may never do this (agents never publish).</summary>
    Denied,

    /// <summary>The linter blocked the text. <see cref="IncidentResult.Rules"/> names the rules, never the text.</summary>
    LintBlocked,

    /// <summary>Publishing waits for owner approval (doc 15). Nothing went out.</summary>
    ApprovalPending,

    NotFound,

    /// <summary>The call is not valid in the current state, or <c>statusincidents.free_text</c> is <c>templated_only</c> and the text is not a template.</summary>
    Invalid,

    /// <summary>The module is off, or signing is on and no signer is bound.</summary>
    Unavailable,
}

/// <summary>The outcome of an incident or maintenance call.</summary>
public sealed record IncidentResult(
    IncidentOutcome Outcome, StatusIncident? Incident = null, StatusMaintenance? Maintenance = null, IReadOnlyList<string>? Rules = null)
{
    public bool IsOk => Outcome == IncidentOutcome.Ok;
}

/// <summary>A new incident draft.</summary>
public sealed record NewIncident(string Title, IncidentImpact Impact, IReadOnlyList<string> ComponentIds, string Message);

/// <summary>A new maintenance draft.</summary>
public sealed record NewMaintenance(string Title, DateTimeOffset StartsAt, DateTimeOffset EndsAt, IReadOnlyList<string> ComponentIds);

/// <summary>
/// Authoring and publishing of incidents and maintenance (doc 77 section 6). Every call names its <see cref="Principal"/>, which
/// is the actor of the audit event. Only a <c>user</c> with <c>status.incident.publish</c> publishes; the optional policy is the only
/// other publisher and posts only templates.
/// </summary>
public interface IIncidentService
{
    ValueTask<IncidentResult> CreateDraftAsync(NewIncident request, Principal actor, CancellationToken ct);

    /// <summary>Adds a draft update to an incident (a new seq).</summary>
    ValueTask<IncidentResult> AddUpdateAsync(Guid incidentId, IncidentPhase phase, string message, Principal actor, CancellationToken ct);

    /// <summary>Edits a draft update: a new revision, the old one is kept. A published update cannot be edited (post a correction instead).</summary>
    ValueTask<IncidentResult> EditDraftUpdateAsync(Guid incidentId, int seq, string message, Principal actor, CancellationToken ct);

    /// <summary>Lints, gets approval and publishes the incident with its draft updates, then republishes the snapshot.</summary>
    ValueTask<IncidentResult> PublishAsync(Guid incidentId, Principal actor, CancellationToken ct);

    /// <summary>Replaces the text of a published update with "[removed]" in the next snapshot; the original stays in the store with its hash.</summary>
    ValueTask<IncidentResult> RedactAsync(Guid incidentId, int seq, string reason, Principal actor, CancellationToken ct);

    ValueTask<IncidentResult> CreateMaintenanceDraftAsync(NewMaintenance request, Principal actor, CancellationToken ct);

    ValueTask<IncidentResult> PublishMaintenanceAsync(Guid maintenanceId, Principal actor, CancellationToken ct);

    /// <summary>Builds a template draft from a Kodo suggestion (service principal only); a second suggestion for the same Kodo incident adds nothing.</summary>
    ValueTask<IncidentResult> SuggestDraftAsync(IncidentSuggestion suggestion, Principal actor, CancellationToken ct);

    /// <summary>The optional policy (doc 77 section 6.3): publishes an unchanged template draft after the delay, as <c>system:status-policy</c>.</summary>
    ValueTask<IncidentResult> PolicyPublishAsync(Guid incidentId, CancellationToken ct);

    /// <summary>Pins a component to a state with a reason and an expiry (needs <c>status.component.manage</c>).</summary>
    ValueTask<IncidentOutcome> SetOverrideAsync(string componentId, ComponentState state, string reason, DateTimeOffset expiresAt, Principal actor, CancellationToken ct);

    /// <summary>Creates or replaces a component and its sources (needs <c>status.component.manage</c>).</summary>
    ValueTask<IncidentOutcome> SetComponentAsync(StatusComponent component, IReadOnlyList<ComponentSource> sources, Principal actor, CancellationToken ct);
}
