// TODO(component): move to the Company component project when PR #125 merges.
using Bazaar.Contracts.Gc;

namespace Bazaar.Server.Org;

/// <summary>What a reports_to change did.</summary>
public enum OrgReportsToOutcome
{
    /// <summary>The edge was set, or it replaced the agent's live edge in that scope.</summary>
    Applied,

    /// <summary>The live edge already points at the same manager. Nothing was written.</summary>
    Unchanged,

    /// <summary>The request is not allowed, for example an agent reporting to itself.</summary>
    Refused,

    /// <summary>The new edge would close a cycle within its scope. Nothing was written.</summary>
    Cycle,

    /// <summary>The live edge changed under the request, or a concurrent writer set one first. Nothing was written.</summary>
    Conflict,
}

/// <summary>The result of a reports_to change. <see cref="Relation"/> is the edge now live, when there is one.</summary>
public sealed record OrgReportsToResult(OrgReportsToOutcome Outcome, OrgRelation? Relation = null, string? Reason = null);

/// <summary>
/// Sets or replaces an agent's <c>reports_to</c> edge in one scope (doc 24 section 2). There is at most one live edge per subject
/// and scope: the new edge replaces it, which ends the old row and inserts the new one in one store transaction. The cycle rule
/// lives in the store (migration 0021); a cycle comes back as <see cref="OrgReportsToOutcome.Cycle"/>.
/// <para>
/// Only the owner approves an edge (<c>org.relation_approver</c> is <c>owner</c>; the <c>project_lead</c> option is not modelled).
/// No GC line is written: doc 24 section 2 announces loans only.
/// </para>
/// <para>
/// An edge grants no authority (doc 24 section 2). Writing one changes only who an item is routed to for approval.
/// </para>
/// </summary>
public sealed class OrgReportsToService(IOrgRelationStore relations, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Sets the edge <paramref name="fromAgentId"/> reports to <paramref name="toAgentId"/> in <paramref name="projectId"/> (null is company-wide).</summary>
    public async Task<OrgReportsToResult> SetAsync(
        Guid fromAgentId, Guid toAgentId, Guid? projectId, OrgActor actor, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);

        if (actor.Kind != AuthorKind.Owner)
            return new OrgReportsToResult(OrgReportsToOutcome.Refused, Reason: "Only the owner may set a reports_to edge.");
        if (fromAgentId == toAgentId)
            return new OrgReportsToResult(OrgReportsToOutcome.Refused, Reason: "An agent cannot report to itself.");

        var scope = await relations.ListByScopeAsync(projectId, ct: ct).ConfigureAwait(false);
        var live = scope.FirstOrDefault(r => r.Kind == OrgRelationKind.ReportsTo && r.FromAgentId == fromAgentId);
        if (live is not null && live.ToAgentId == toAgentId)
            return new OrgReportsToResult(OrgReportsToOutcome.Unchanged, live);

        var now = _time.GetUtcNow();
        // The end cannot precede the old edge's start (CHECK org_relation_span), so an edge that has not begun ends at its start.
        var endsAt = live is { } old && now < old.StartsAt ? old.StartsAt : now;
        var next = new NewOrgRelation(Guid.CreateVersion7(), OrgRelationKind.ReportsTo, fromAgentId, toAgentId, projectId, now, actor.PrincipalId);
        try
        {
            var stored = await relations.ReplaceAsync(live?.Id, live?.Version ?? 0, next, endsAt, ct).ConfigureAwait(false);
            return stored is null
                ? new OrgReportsToResult(OrgReportsToOutcome.Conflict, Reason: "The reports_to edge changed while it was being set.")
                : new OrgReportsToResult(OrgReportsToOutcome.Applied, stored);
        }
        catch (OrgCycleException)
        {
            return new OrgReportsToResult(OrgReportsToOutcome.Cycle, Reason: "The edge would close a reports_to cycle in this scope.");
        }
    }
}
