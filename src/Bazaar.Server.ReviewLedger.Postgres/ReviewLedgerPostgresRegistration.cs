using Bazaar.Server.ReviewLedger.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.ReviewLedger.Postgres;

/// <summary>Composition of the Postgres review store.</summary>
public static class ReviewLedgerPostgresRegistration
{
    /// <summary>
    /// Replaces the review store with <see cref="PgReviewStore"/> when an <c>NpgsqlDataSource</c> is registered (common/0013); with none,
    /// the fail-closed Unavailable store is used and health names the gap (owner, 2026-12-06: no in-memory fallback). Works before or after <c>AddBazaarReviewLedger</c>.
    /// </summary>
    public static IServiceCollection AddBazaarReviewLedgerPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IReviewStore>(sp =>
            sp.GetService<NpgsqlDataSource>() is { } dataSource
                ? new PgReviewStore(dataSource)
                : new UnavailableReviewStore(ReviewLedgerDegradation.Report(sp, "store"))));
        return services;
    }
}
