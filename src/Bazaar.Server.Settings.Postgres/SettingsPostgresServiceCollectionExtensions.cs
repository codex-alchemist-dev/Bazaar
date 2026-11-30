using Cdax.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Settings.Postgres;

/// <summary>Registers the Postgres-backed settings store.</summary>
public static class SettingsPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="NpgsqlSettingStore"/> as <see cref="ISettingStore"/> (TryAdd). It resolves <c>NpgsqlDataSource</c>,
    /// <see cref="ISettingAuditSink"/> and <see cref="SettingRegistry"/> from the container, so the host registers the audit sink and
    /// the registry before it calls this. Needs an <c>NpgsqlDataSource</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarSettingsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ISettingStore, NpgsqlSettingStore>();
        services.TryAddSingleton<IInstallSettingValues, NpgsqlInstallSettingValues>();
        return services;
    }
}
