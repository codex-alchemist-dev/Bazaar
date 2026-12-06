using Bazaar.Degradation;
using Bazaar.Server.ReviewLedger.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.ReviewLedger;

/// <summary>Names the review ledger part that has no durable store and reports it to health. Resolution-time, never throws.</summary>
public static class ReviewLedgerDegradation
{
    /// <summary>The module id used on health entries.</summary>
    public const string Module = "review-ledger";

    /// <summary>What the durable store needs: a database, through the review ledger Postgres provider.</summary>
    public const string DurableStoreNeed = "a database (NpgsqlDataSource) and the review ledger Postgres provider";

    /// <summary>Builds the degraded part for <paramref name="part"/> and reports it when a health sink is registered.</summary>
    public static DegradedPart Report(IServiceProvider sp, string part)
    {
        ArgumentNullException.ThrowIfNull(sp);
        DegradedPart degraded = new(Module, part, [DurableStoreNeed]);
        sp.GetService<IDegradedParts>()?.Report(degraded.Module, degraded.Part, degraded.Missing);
        return degraded;
    }
}

/// <summary>
/// <see cref="IReviewStore"/> for a host with no database (owner, 2026-12-06: no in-memory fallback). An append throws
/// <see cref="PartUnavailableException"/>, so no review is claimed as recorded that was not.
/// </summary>
public sealed class UnavailableReviewStore(DegradedPart part) : IReviewStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task<ReviewRecordResult> AppendAsync(ReviewRecord review, int maxReviewersPerPr, DateTimeOffset createdAt, CancellationToken cancellationToken) =>
        Task.FromException<ReviewRecordResult>(new PartUnavailableException(Part));
}
