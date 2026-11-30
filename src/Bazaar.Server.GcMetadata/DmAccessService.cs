using System.Text.Json.Nodes;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Members;
using Bazaar.Server.Security.Audit;

namespace Bazaar.Server.GcMetadata;

/// <summary>
/// The DM access flow (docs/design/01-gc-data-model.md, DM owner-read flow; docs/design/32, Per-GC). The owner reads every DM; others
/// request access; each request, decision, revocation, refusal and owner read is audited.
/// Requests live in the one <see cref="IGcAccessRequestStore"/>, whose approved rows <c>IGcReadAccess</c> reads.
/// </summary>
public sealed class DmAccessService(
    IDmDirectory directory,
    IGcAccessRequestStore requests,
    IDmAccessEvents events,
    IAuditLog audit,
    IDmAccessOptionsSource? options = null,
    TimeProvider? time = null) : IDmAccessService, IDmReadAuthorizer
{
    private readonly IDmAccessOptionsSource _options = options ?? new StaticDmAccessOptionsSource(new DmAccessOptions());
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <inheritdoc />
    public async Task<DmAccessResult> RequestAsync(DmActor requester, Guid gcId, CancellationToken ct)
    {
        if (requester.Id == Guid.Empty)
            throw new ArgumentException("The requester id must not be empty.", nameof(requester));

        var dm = await directory.FindAsync(gcId, ct).ConfigureAwait(false);
        if (dm is null)
            return new DmAccessResult(DmAccessOutcome.NotADm, null);

        if (requester.Kind == PrincipalKind.Owner || dm.ActiveMembers.Contains(requester.Id))
            return new DmAccessResult(DmAccessOutcome.AlreadyAllowed, null);

        var existing = (await requests.ListAsync(gcId, ct).ConfigureAwait(false)).Where(r => r.Requester == requester.Id).ToList();
        if (existing.FirstOrDefault(r => r.Status == GcAccessStatus.Approved) is { } approved)
            return new DmAccessResult(DmAccessOutcome.AlreadyAllowed, approved);
        if (existing.FirstOrDefault(r => r.Status == GcAccessStatus.Pending) is { } pending)
            return new DmAccessResult(DmAccessOutcome.AlreadyPending, pending);

        var now = _time.GetUtcNow();
        var requestId = await requests.CreateAsync(gcId, requester.Id, ct).ConfigureAwait(false);
        var request = await requests.GetAsync(requestId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Access request {requestId:D} vanished after it was created.");
        await events.AppendAsync(gcId, "access_requested", request.Id, requester.Id, requester.Id, ct).ConfigureAwait(false);
        await WriteAuditAsync(now, requester, "dm.access.requested", gcId, request.Id, requester.Id, ct).ConfigureAwait(false);
        return new DmAccessResult(DmAccessOutcome.Requested, request);
    }

    /// <inheritdoc />
    public async Task<DmAccessResult> DecideAsync(DmActor decider, Guid requestId, bool approve, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        var request = await requests.GetAsync(requestId, ct).ConfigureAwait(false);

        // A decision is several writes (row, system event, seq, audit). When an earlier call died after the row was resolved, the
        // request is decided but has no seq: a grant in that state reads nothing. The same decision made again finishes it.
        if (request is { DecidedSeq: null } stranded
            && (approve ? GcAccessStatus.Approved : GcAccessStatus.Denied) == stranded.Status)
        {
            return await FinishStrandedAsync(decider, stranded, approve, now, ct).ConfigureAwait(false);
        }

        if (request is null || request.Status != GcAccessStatus.Pending)
            return new DmAccessResult(DmAccessOutcome.NotPending, request);

        var dm = await directory.FindAsync(request.GcId, ct).ConfigureAwait(false);
        if (dm is null)
            return new DmAccessResult(DmAccessOutcome.NotADm, request);

        if (!await MayDecideAsync(decider, dm, request, ct).ConfigureAwait(false))
        {
            await WriteAuditAsync(now, decider, "dm.access.refused", request.GcId, request.Id, request.Requester, ct).ConfigureAwait(false);
            return new DmAccessResult(DmAccessOutcome.NotAllowed, request);
        }

        var decision = approve ? GcAccessDecision.Approved : GcAccessDecision.Denied;
        if (!await requests.ResolveAsync(requestId, decision, decider.Id, now, ct).ConfigureAwait(false))
            return new DmAccessResult(DmAccessOutcome.NotPending, request);

        var seq = await events.AppendAsync(request.GcId, approve ? "access_granted" : "access_denied", request.Id, request.Requester, decider.Id, ct).ConfigureAwait(false);
        await requests.SetDecidedSeqAsync(request.Id, seq, ct).ConfigureAwait(false);
        await WriteAuditAsync(now, decider, approve ? "dm.access.granted" : "dm.access.denied", request.GcId, request.Id, request.Requester, ct).ConfigureAwait(false);
        return new DmAccessResult(
            approve ? DmAccessOutcome.Granted : DmAccessOutcome.Denied,
            request with { Status = approve ? GcAccessStatus.Approved : GcAccessStatus.Denied, DecidedBy = decider.Id, DecidedSeq = seq, DecidedAt = now });
    }

    private async Task<DmAccessResult> FinishStrandedAsync(DmActor decider, GcAccessRequestRecord request, bool approve, DateTimeOffset now, CancellationToken ct)
    {
        var dm = await directory.FindAsync(request.GcId, ct).ConfigureAwait(false);
        if (dm is null)
            return new DmAccessResult(DmAccessOutcome.NotADm, request);
        if (!await MayDecideAsync(decider, dm, request, ct).ConfigureAwait(false))
        {
            await WriteAuditAsync(now, decider, "dm.access.refused", request.GcId, request.Id, request.Requester, ct).ConfigureAwait(false);
            return new DmAccessResult(DmAccessOutcome.NotAllowed, request);
        }

        var seq = await events.AppendAsync(request.GcId, approve ? "access_granted" : "access_denied", request.Id, request.Requester, decider.Id, ct).ConfigureAwait(false);
        await requests.SetDecidedSeqAsync(request.Id, seq, ct).ConfigureAwait(false);
        await WriteAuditAsync(now, decider, approve ? "dm.access.granted" : "dm.access.denied", request.GcId, request.Id, request.Requester, ct).ConfigureAwait(false);
        return new DmAccessResult(approve ? DmAccessOutcome.Granted : DmAccessOutcome.Denied, request with { DecidedSeq = seq });
    }

    /// <inheritdoc />
    public async Task<DmAccessResult> RevokeAsync(DmActor decider, Guid requestId, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        var request = await requests.GetAsync(requestId, ct).ConfigureAwait(false);
        if (request is null || request.Status != GcAccessStatus.Approved)
            return new DmAccessResult(DmAccessOutcome.NotPending, request);

        var dm = await directory.FindAsync(request.GcId, ct).ConfigureAwait(false);
        if (dm is null)
            return new DmAccessResult(DmAccessOutcome.NotADm, request);

        if (!await MayDecideAsync(decider, dm, request, ct).ConfigureAwait(false))
        {
            await WriteAuditAsync(now, decider, "dm.access.refused", request.GcId, request.Id, request.Requester, ct).ConfigureAwait(false);
            return new DmAccessResult(DmAccessOutcome.NotAllowed, request);
        }

        // The row is revoked first, so a failure while writing the event or audit entry never leaves the grant open.
        if (!await requests.RevokeAsync(requestId, decider.Id, now, ct).ConfigureAwait(false))
            return new DmAccessResult(DmAccessOutcome.NotPending, request);

        await events.AppendAsync(request.GcId, "access_revoked", request.Id, request.Requester, decider.Id, ct).ConfigureAwait(false);
        await WriteAuditAsync(now, decider, "dm.access.revoked", request.GcId, request.Id, request.Requester, ct).ConfigureAwait(false);
        return new DmAccessResult(DmAccessOutcome.Revoked, request with { Status = GcAccessStatus.Revoked });
    }

    /// <inheritdoc />
    public async Task<DmAccessListResult> ListPendingAsync(DmActor viewer, Guid gcId, CancellationToken ct)
    {
        var dm = await directory.FindAsync(gcId, ct).ConfigureAwait(false);
        if (dm is null)
            return new DmAccessListResult(DmAccessOutcome.NotADm, []);

        if (!await MayDecideAsync(viewer, dm, null, ct).ConfigureAwait(false))
            return new DmAccessListResult(DmAccessOutcome.NotAllowed, []);

        return new DmAccessListResult(DmAccessOutcome.Requested, await requests.ListPendingAsync(gcId, ct).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public async Task<DmReadDecision> AuthorizeReadAsync(DmActor viewer, Guid gcId, CancellationToken ct)
    {
        var dm = await directory.FindAsync(gcId, ct).ConfigureAwait(false);
        if (dm is null)
            return new DmReadDecision(false, DmReadBasis.None, false);

        if (dm.ActiveMembers.Contains(viewer.Id))
            return new DmReadDecision(true, DmReadBasis.Member, false);

        if (viewer.Kind == PrincipalKind.Owner)
        {
            await WriteAuditAsync(_time.GetUtcNow(), viewer, "dm.owner_read", gcId, null, null, ct).ConfigureAwait(false);
            var settings = await _options.GetAsync(ct).ConfigureAwait(false);
            return new DmReadDecision(true, DmReadBasis.Owner, settings.ShowOwnerReadMarker);
        }

        // A grant reads forward from its decided seq only; one still missing its seq grants nothing yet (doc 32).
        var granted = (await requests.ListAsync(gcId, ct).ConfigureAwait(false))
            .Any(r => r.Requester == viewer.Id && r.Status == GcAccessStatus.Approved && r.DecidedSeq is not null);
        return granted ? new DmReadDecision(true, DmReadBasis.Grant, false) : new DmReadDecision(false, DmReadBasis.None, false);
    }

    // The owner always decides. A member decides only when the setting allows it, never for their own request. An agent never decides.
    private async Task<bool> MayDecideAsync(DmActor decider, DmInfo dm, GcAccessRequestRecord? request, CancellationToken ct)
    {
        if (decider.Kind == PrincipalKind.Agent)
            return false;
        if (decider.Kind == PrincipalKind.Owner)
            return true;
        var options = await _options.GetAsync(ct).ConfigureAwait(false);
        return options.Approvers == DmApprovers.OwnerOrDmMember
            && decider.Id != request?.Requester
            && dm.ActiveMembers.Contains(decider.Id);
    }

    private Task WriteAuditAsync(DateTimeOffset at, DmActor actor, string kind, Guid gcId, Guid? requestId, Guid? requester, CancellationToken ct)
    {
        var payload = new JsonObject
        {
            ["gc_id"] = gcId.ToString("D"),
            ["actor_kind"] = actor.Kind.ToString().ToLowerInvariant(),
        };
        if (requestId is { } r)
            payload["request_id"] = r.ToString("D");
        if (requester is { } q)
            payload["requester"] = q.ToString("D");
        return audit.AppendAsync(new AuditEntry(at, actor.Id.ToString("D"), kind, payload.ToJsonString()), ct);
    }
}
