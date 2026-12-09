using Bazaar.Server.Portability.Personal;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Diagnostics.Postgres;

/// <summary>Registers the Postgres-backed crash diagnostics stores.</summary>
public static class DiagnosticsPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers the crash store, install directory and diagnosis store as their Abstractions interfaces (TryAdd). Needs the shared
    /// <c>NpgsqlDataSource</c> and <c>TimeProvider</c> in the container. The Adapters module (<c>AddBazaarDiagnosticsModule</c>) resolves
    /// these; the host calls both.
    /// </summary>
    public static IServiceCollection AddBazaarDiagnosticsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<PostgresCrashInstallDirectory>();
        services.TryAddSingleton<ICrashInstallDirectory>(sp => sp.GetRequiredService<PostgresCrashInstallDirectory>());
        services.TryAddSingleton<ICrashInstallRegistry>(sp => sp.GetRequiredService<PostgresCrashInstallDirectory>());
        services.TryAddSingleton<PostgresCrashStore>();
        services.TryAddSingleton<ICrashIntakeStore>(sp => sp.GetRequiredService<PostgresCrashStore>());
        services.TryAddSingleton<ICrashActionOutbox>(sp => sp.GetRequiredService<PostgresCrashStore>());
        services.TryAddSingleton<ICrashRetention>(sp => sp.GetRequiredService<PostgresCrashStore>());
        services.TryAddSingleton<ICrashErasure>(sp => sp.GetRequiredService<PostgresCrashStore>());
        services.TryAddSingleton<ICrashDiagnosisStore>(sp => sp.GetRequiredService<PostgresCrashStore>());
        services.TryAddSingleton<ICrashReportReader>(sp => sp.GetRequiredService<PostgresCrashStore>());
        // The personal-field export reads the sealed rows through this contributor (doc 14); it opens through the registered sealer.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPersonalFieldContributor, CrashIntakePersonalFieldContributor>(sp =>
            new CrashIntakePersonalFieldContributor(sp.GetRequiredService<NpgsqlDataSource>(), sp.GetRequiredService<ICrashPayloadSealer>())));
        return services;
    }
}
