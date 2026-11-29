using Bazaar.Server.Vault.Data;
using Bazaar.Server.Vault.Index;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Vault.Postgres;

/// <summary>Registers the Postgres stores of the Vault component.</summary>
public static class VaultPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Postgres implementations of the Vault store contracts and the Constellation's graph index (TryAdd). The host
    /// calls this next to the Vault component and before it composes the Vault index catch-up. Needs an <c>NpgsqlDataSource</c>
    /// in the container.
    /// </summary>
    public static IServiceCollection AddBazaarVaultPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IVaultGraphIndex>(sp => new VaultIndexRepository(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IVaultIndexStore>(sp => new VaultIndexRepository(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IVaultStateStore>(sp => new VaultStateRepository(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IVaultCommitStore>(sp => new VaultCommitRepository(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IVaultSearchStore>(sp => new VaultSearchRepository(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}
