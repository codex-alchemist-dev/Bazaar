using Cdax.Core;

namespace Bazaar.Server.ExportFramework;

/// <summary>The states of an <c>export_run</c> row (doc 76 section 5.4).</summary>
public enum ExportRunState
{
    /// <summary>Accepted and waiting.</summary>
    Queued,

    /// <summary>The provider is running.</summary>
    Running,

    /// <summary>Finished and every file checked.</summary>
    Complete,

    /// <summary>Refused or failed; <see cref="ExportRunRecord.ErrorCode"/> says why.</summary>
    Failed,

    /// <summary>Cancelled part way; any partial files were removed.</summary>
    Incomplete,
}

/// <summary>One export run, as the <c>export_run</c> table holds it (doc 76 section 5.4).</summary>
public sealed record ExportRunRecord(
    Guid RunId,
    string ProviderId,
    string FormatVersion,
    Principal Requester,
    string ScopeKind,
    string? ScopeId,
    ExportRunState State,
    IReadOnlyList<ExportFileRef> Files,
    Guid? TokenId,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    string? ErrorCode);

/// <summary>Where run records live. A Postgres store writes <c>export_run</c>; the process-local store ships in the module.</summary>
public interface IExportRunStore
{
    /// <summary>Inserts a new run or replaces the record with the same run id.</summary>
    ValueTask SaveAsync(ExportRunRecord run, CancellationToken ct);

    /// <summary>Gets one run, or null.</summary>
    ValueTask<ExportRunRecord?> GetAsync(Guid runId, CancellationToken ct);

    /// <summary>The runs of one requester, newest first (the <c>export_run_requester</c> index).</summary>
    ValueTask<IReadOnlyList<ExportRunRecord>> ListByRequesterAsync(Principal requester, int limit, CancellationToken ct);

    /// <summary>Complete runs that finished before <paramref name="cutoff"/>.</summary>
    ValueTask<IReadOnlyList<ExportRunRecord>> ListFinishedBeforeAsync(DateTimeOffset cutoff, CancellationToken ct);
}

/// <summary>Where the files of a run live while they wait for download. Behind it sits the blob store or a directory.</summary>
public interface IExportFileStore
{
    /// <summary>Opens a new file of a run for writing. The path is already checked.</summary>
    ValueTask<Stream> CreateAsync(Guid runId, string path, CancellationToken ct);

    /// <summary>Opens a stored file for reading, or null when it is not there.</summary>
    ValueTask<Stream?> OpenReadAsync(Guid runId, string path, CancellationToken ct);

    /// <summary>Removes every file of a run. Safe to call twice.</summary>
    ValueTask DeleteRunAsync(Guid runId, CancellationToken ct);

    /// <summary>True when the store can take a write now (readiness, doc 76 section 5.7).</summary>
    ValueTask<bool> IsReachableAsync(CancellationToken ct);
}
