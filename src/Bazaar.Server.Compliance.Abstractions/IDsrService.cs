using Bazaar.Erasure.Abstractions;

namespace Bazaar.Server.Compliance;

/// <summary>Why a data-subject operation did not proceed.</summary>
public enum DsrError
{
    /// <summary>No store, audit log or settings were composed. The module fails closed and runs nothing.</summary>
    NotConfigured = 0,

    /// <summary>The request does not exist.</summary>
    NotFound = 1,

    /// <summary>The request is already completed or refused.</summary>
    AlreadyClosed = 2,

    /// <summary>The person id or the actor is not usable.</summary>
    Invalid = 3,

    /// <summary>Another caller changed the request first.</summary>
    Conflict = 4,

    /// <summary>A queued deletion was fulfilled again without the owner's signed approval. The request keeps its state.</summary>
    ApprovalRequired = 5,
}

/// <summary>The outcome of a submit or fulfil call.</summary>
/// <param name="Error">Set when the call did not proceed. Null otherwise.</param>
/// <param name="Request">The request after the call. Null on <see cref="DsrError.NotConfigured"/>, <see cref="DsrError.NotFound"/> and <see cref="DsrError.Invalid"/>.</param>
/// <param name="AccessReport">The access report of a completed <see cref="DsrKind.Access"/> request. Null otherwise.</param>
public sealed record DsrResult(DsrError? Error, DataSubjectRequest? Request, AccessReport? AccessReport = null)
{
    /// <summary>True when the call proceeded.</summary>
    public bool Succeeded => Error is null;

    /// <summary>A failed call.</summary>
    public static DsrResult Fail(DsrError error, DataSubjectRequest? request = null) => new(error, request);
}

/// <summary>
/// The data-subject request engine (doc 48 section 12). Every state change appends an audit entry with ids and counts only.
/// Owner-only: the HTTP routes check the caller, and the engine takes the owner id as given.
/// </summary>
public interface IDsrService
{
    /// <summary>False when the store, audit log or settings are not composed. Every call then returns <see cref="DsrError.NotConfigured"/>.</summary>
    bool IsAvailable { get; }

    /// <summary>Records a new request. The due date is the receipt time plus <c>compliance.dsr.due_days</c>.</summary>
    Task<DsrResult> SubmitAsync(Guid owner, Guid personId, DsrKind kind, CancellationToken ct = default);

    /// <summary>
    /// Runs a request. A deletion needs <paramref name="approval"/>, the owner's signed approval: without it the request is refused and nothing
    /// runs. A deletion held by a legal hold stays in progress (queued) and can be fulfilled again later.
    /// </summary>
    Task<DsrResult> FulfilAsync(Guid owner, Guid requestId, OwnerErasureApproval? approval, CancellationToken ct = default);

    /// <summary>One request, or a <see cref="DsrError.NotFound"/> result.</summary>
    Task<DsrResult> GetAsync(Guid requestId, CancellationToken ct = default);

    /// <summary>Requests, newest first.</summary>
    Task<IReadOnlyList<DataSubjectRequest>> ListAsync(DsrStatus? status, int limit, CancellationToken ct = default);
}
