using Bazaar.Server.Health.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Health.Postgres;

/// <summary>Registers the Postgres stores of Bazaar.Server.Health.</summary>
public static class HealthPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PgMetricStore"/> as <see cref="IMetricStore"/> and <see cref="PgHealthReportStore"/> as
    /// <see cref="IHealthReportStore"/>. Each store is Postgres when an <see cref="NpgsqlDataSource"/> is in the container at resolve
    /// time (the <c>health</c> migrations create <c>metric_samples</c> and <c>health_reports</c>), otherwise the Unavailable stand-in (empty reads, refused writes, a degraded part on health; owner 2026-12-06).
    /// It replaces the in-memory default that <c>AddBazaarHealth</c> registers, and leaves any other registration a host or test
    /// made first. It also works when called before <c>AddBazaarHealth</c>, because that call's TryAdd then does nothing.
    /// </summary>
    public static IServiceCollection AddBazaarHealthPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        ReplaceDefault<IMetricStore, UnavailableMetricStore>(services, sp =>
            sp.GetService<NpgsqlDataSource>() is { } dataSource ? new PgMetricStore(dataSource) : new UnavailableMetricStore(sp));
        ReplaceDefault<IHealthReportStore, UnavailableHealthReportStore>(services, sp =>
            sp.GetService<NpgsqlDataSource>() is { } dataSource ? new PgHealthReportStore(dataSource) : new UnavailableHealthReportStore(sp));
        return services;
    }

    /// <summary>Swaps the Unavailable default for <paramref name="factory"/>, or adds it when no registration exists yet.</summary>
    private static void ReplaceDefault<TService, TDefault>(IServiceCollection services, Func<IServiceProvider, TService> factory)
        where TService : class
    {
        var existing = services.FirstOrDefault(d => d.ServiceType == typeof(TService));
        if (existing is null || existing.ImplementationType == typeof(TDefault))
            services.Replace(ServiceDescriptor.Singleton(factory));
    }
}
