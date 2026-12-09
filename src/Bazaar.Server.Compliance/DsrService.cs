using Bazaar.Erasure.Abstractions;
using Bazaar.Server.Security.Audit;
using Cdax.Settings;

namespace Bazaar.Server.Compliance;

/// <summary>
/// The data-subject request engine (doc 48 section 12). It fails closed: with no store, audit log or settings composed, every call returns
/// <see cref="DsrError.NotConfigured"/> and nothing runs. Every state change appends an audit entry; the state is stored and audited before
/// anything irreversible runs, so a failing audit stops an erasure. Deletion needs the owner's signed approval, which the erasure service
/// verifies; without it the request is refused. A deletion held by a legal hold stays in progress.
/// </summary>
public sealed class DsrService(
    IDsrStore? store = null,
    IAuditLog? audit = null,
    ISettingStore? settings = null,
    IDataSubjectExporter? exporter = null,
    IOwnerErasureService? erasure = null,
    IAccessReportBuilder? accessReports = null,
    TimeProvider? time = null) : IDsrService
{
    /// <summary>Outcome code: a deletion arrived without the owner's signed approval.</summary>
    public const string OutcomeApprovalRequired = "approval_required";

    /// <summary>Outcome code: no erasure service is composed.</summary>
    public const string OutcomeErasureNotComposed = "erasure_not_composed";

    /// <summary>Outcome code: a legal hold queued the deletion.</summary>
    public const string OutcomeHeldQueued = "held_queued";

    /// <summary>Outcome code: the erasure ran but did not finish; it can be fulfilled again.</summary>
    public const string OutcomeErasureIncomplete = "erasure_incomplete";

    /// <summary>Outcome code: the request completed.</summary>
    public const string OutcomeComplete = "complete";

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <inheritdoc />
    public bool IsAvailable => store is not null && audit is not null && settings is not null;

    /// <inheritdoc />
    public async Task<DsrResult> SubmitAsync(Guid owner, Guid personId, DsrKind kind, CancellationToken ct = default)
    {
        if (!IsAvailable)
            return DsrResult.Fail(DsrError.NotConfigured);
        if (owner == Guid.Empty || personId == Guid.Empty || !Enum.IsDefined(kind))
            return DsrResult.Fail(DsrError.Invalid);

        var now = _time.GetUtcNow();
        var days = await settings!.GetAsync(ComplianceSettings.DsrDueDays, cancellationToken: ct).ConfigureAwait(false);
        var request = new DataSubjectRequest(Guid.NewGuid(), personId, kind, now, now.AddDays(days), DsrStatus.Open, Actor(owner));
        await store!.AddAsync(request, ct).ConfigureAwait(false);
        await DsrAudit.AppendAsync(audit!, _time, request.RequestedBy, DsrAuditKinds.Received, request, ct).ConfigureAwait(false);
        return new DsrResult(null, request);
    }

    /// <inheritdoc />
    public async Task<DsrResult> FulfilAsync(Guid owner, Guid requestId, OwnerErasureApproval? approval, CancellationToken ct = default)
    {
        if (!IsAvailable)
            return DsrResult.Fail(DsrError.NotConfigured);
        if (owner == Guid.Empty)
            return DsrResult.Fail(DsrError.Invalid);

        var request = await store!.GetAsync(requestId, ct).ConfigureAwait(false);
        if (request is null)
            return DsrResult.Fail(DsrError.NotFound);
        if (request.Status is DsrStatus.Completed or DsrStatus.Refused)
            return DsrResult.Fail(DsrError.AlreadyClosed, request);

        return request.Kind switch
        {
            DsrKind.Export => await ExportAsync(owner, request, ct).ConfigureAwait(false),
            DsrKind.Deletion => await DeleteAsync(owner, request, approval, ct).ConfigureAwait(false),
            DsrKind.Access => await AccessAsync(owner, request, ct).ConfigureAwait(false),
            _ => DsrResult.Fail(DsrError.Invalid, request),
        };
    }

    /// <inheritdoc />
    public async Task<DsrResult> GetAsync(Guid requestId, CancellationToken ct = default)
    {
        if (!IsAvailable)
            return DsrResult.Fail(DsrError.NotConfigured);
        var request = await store!.GetAsync(requestId, ct).ConfigureAwait(false);
        return request is null ? DsrResult.Fail(DsrError.NotFound) : new DsrResult(null, request);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DataSubjectRequest>> ListAsync(DsrStatus? status, int limit, CancellationToken ct = default) =>
        IsAvailable ? await store!.ListAsync(status, Math.Clamp(limit, 1, 500), ct).ConfigureAwait(false) : [];

    private async Task<DsrResult> ExportAsync(Guid owner, DataSubjectRequest request, CancellationToken ct)
    {
        var actor = Actor(owner);
        var running = await MoveAsync(actor, request, request with { Status = DsrStatus.InProgress }, DsrAuditKinds.InProgress, ct).ConfigureAwait(false);
        if (running is null)
            return DsrResult.Fail(DsrError.Conflict, request);

        var result = await (exporter ?? new UnavailableDataSubjectExporter()).ExportAsync(request.PersonId, actor, ct).ConfigureAwait(false);
        var final = result.Succeeded
            ? Close(running, DsrStatus.Completed, OutcomeComplete, result.ResultRef)
            : Close(running, DsrStatus.Refused, result.RefusalReason ?? "export_refused", null);
        return await FinishAsync(actor, running, final, result.Succeeded ? DsrAuditKinds.Completed : DsrAuditKinds.Refused, null, ct).ConfigureAwait(false);
    }

    private async Task<DsrResult> AccessAsync(Guid owner, DataSubjectRequest request, CancellationToken ct)
    {
        var actor = Actor(owner);
        var running = await MoveAsync(actor, request, request with { Status = DsrStatus.InProgress }, DsrAuditKinds.InProgress, ct).ConfigureAwait(false);
        if (running is null)
            return DsrResult.Fail(DsrError.Conflict, request);

        var report = (accessReports ?? new AccessReportBuilder()).Build();
        var final = Close(running, DsrStatus.Completed, OutcomeComplete, "access-report:" + request.Id.ToString("N"));
        return await FinishAsync(actor, running, final, DsrAuditKinds.Completed, report, ct).ConfigureAwait(false);
    }

    private async Task<DsrResult> DeleteAsync(Guid owner, DataSubjectRequest request, OwnerErasureApproval? approval, CancellationToken ct)
    {
        var actor = Actor(owner);

        // No approval or no erasure service: refuse before anything runs. A request that is already queued is never closed by a retry
        // that forgot the approval: it answers ApprovalRequired and keeps its state.
        if (approval is null)
        {
            return request.Status == DsrStatus.InProgress
                ? DsrResult.Fail(DsrError.ApprovalRequired, request)
                : await RefuseAsync(actor, request, OutcomeApprovalRequired, ct).ConfigureAwait(false);
        }

        if (erasure is null)
            return await RefuseAsync(actor, request, OutcomeErasureNotComposed, ct).ConfigureAwait(false);

        // The in-progress state is stored and audited first: if either fails, the erasure does not run.
        var running = request.Status == DsrStatus.InProgress
            ? request
            : await MoveAsync(actor, request, request with { Status = DsrStatus.InProgress }, DsrAuditKinds.InProgress, ct).ConfigureAwait(false);
        if (running is null)
            return DsrResult.Fail(DsrError.Conflict, request);

        var outcome = await erasure.EraseAsync(owner, request.PersonId, approval, ct).ConfigureAwait(false);
        if (outcome.Refusal is { } refusal)
        {
            var code = "erasure_refused_" + RefusalCode(refusal);
            if (request.Status != DsrStatus.InProgress)
                return await RefuseAsync(actor, running, code, ct).ConfigureAwait(false);

            // A retry of a queued deletion that the erasure service refuses (for example an expired signature) keeps the request queued.
            return await FinishAsync(actor, running, running with { Outcome = code }, DsrAuditKinds.Queued, null, ct).ConfigureAwait(false);
        }

        var report = outcome.Report!;
        var summary = new DsrErasureSummary(
            report.KeyOutcome.ToString(),
            report.Participants.Count(p => p.Result.Status == ErasureParticipantStatus.Removed),
            report.Participants.Count(p => p.Result.Status == ErasureParticipantStatus.Failed),
            report.Tombstones?.Appended ?? 0,
            report.IsComplete);

        if (report.IsComplete)
        {
            var done = Close(running, DsrStatus.Completed, OutcomeComplete, "erasure-report:" + request.Id.ToString("N")) with { Erasure = summary };
            return await FinishAsync(actor, running, done, DsrAuditKinds.Completed, null, ct).ConfigureAwait(false);
        }

        // Held by a legal hold, or only partly done: the request stays queued and can be fulfilled again.
        var queued = running with
        {
            Outcome = report.KeyOutcome == PersonKeyOutcome.HeldQueued ? OutcomeHeldQueued : OutcomeErasureIncomplete,
            Erasure = summary,
        };
        return await FinishAsync(actor, running, queued, DsrAuditKinds.Queued, null, ct).ConfigureAwait(false);
    }

    private async Task<DsrResult> RefuseAsync(string actor, DataSubjectRequest request, string reason, CancellationToken ct)
    {
        var refused = Close(request, DsrStatus.Refused, reason, null);
        return await FinishAsync(actor, request, refused, DsrAuditKinds.Refused, null, ct).ConfigureAwait(false);
    }

    private DataSubjectRequest Close(DataSubjectRequest r, DsrStatus status, string outcome, string? resultRef) =>
        r with { Status = status, Outcome = outcome, ResultRef = resultRef, ClosedAt = _time.GetUtcNow() };

    /// <summary>Stores the new state (when the stored status is still what we read), then audits it. Null means another caller got there first.</summary>
    private async Task<DataSubjectRequest?> MoveAsync(string actor, DataSubjectRequest from, DataSubjectRequest to, string kind, CancellationToken ct)
    {
        if (!await store!.TryUpdateAsync(to, from.Status, ct).ConfigureAwait(false))
            return null;
        await DsrAudit.AppendAsync(audit!, _time, actor, kind, to, ct).ConfigureAwait(false);
        return to;
    }

    private async Task<DsrResult> FinishAsync(string actor, DataSubjectRequest from, DataSubjectRequest to, string kind, AccessReport? report, CancellationToken ct)
    {
        var stored = await MoveAsync(actor, from, to, kind, ct).ConfigureAwait(false);
        return stored is null ? DsrResult.Fail(DsrError.Conflict, from) : new DsrResult(null, stored, report);
    }

    private static string Actor(Guid owner) => "human:" + owner.ToString("D");

    private static string RefusalCode(ErasureRefusal refusal) => refusal switch
    {
        ErasureRefusal.NotApproved => "not_approved",
        ErasureRefusal.SignatureRefused => "signature_refused",
        _ => "invalid",
    };
}
