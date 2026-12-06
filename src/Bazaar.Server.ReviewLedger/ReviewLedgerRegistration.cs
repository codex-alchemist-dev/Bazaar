using Bazaar.Server.ReviewLedger.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.ReviewLedger;

/// <summary>Composition of the review capture module.</summary>
public static class ReviewLedgerRegistration
{
    /// <summary>
    /// Registers review capture with the in-memory store (TryAdd). The Postgres store is added by <c>AddBazaarReviewLedgerPostgres</c>
    /// in <c>Bazaar.Server.ReviewLedger.Postgres</c> (common/0013), which replaces this default.
    /// </summary>
    public static IServiceCollection AddBazaarReviewLedger(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(new ReviewCaptureSettings());
        services.TryAddSingleton<IReviewStore>(sp => new UnavailableReviewStore(ReviewLedgerDegradation.Report(sp, "store")));
        services.TryAddSingleton<IReviewRecorder, ReviewRecorder>();
        return services;
    }
}
