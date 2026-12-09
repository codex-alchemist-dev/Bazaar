using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.WhatIf.Postgres;

/// <summary>Registers the Postgres What If run store.</summary>
public static class WhatIfPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Binds <see cref="PostgresWhatIfRunStore"/> as <see cref="IWhatIfRunStore"/>, replacing the in-memory default. The host must register an
    /// <c>NpgsqlDataSource</c> first. Call before or after <c>AddBazaarWhatIf</c>; the engine resolves the store at first use.
    /// </summary>
    public static IServiceCollection AddBazaarWhatIfPostgres(this IServiceCollection services, SandboxQuotaSettings? quota = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IWhatIfRunStore, PostgresWhatIfRunStore>());
        var settings = (quota ?? new SandboxQuotaSettings()).Validated();
        services.Replace(ServiceDescriptor.Singleton<ISandboxQuota>(sp => new PostgresSandboxQuota(sp.GetRequiredService<Npgsql.NpgsqlDataSource>(), settings, sp.GetService<TimeProvider>())));
        return services;
    }
}
