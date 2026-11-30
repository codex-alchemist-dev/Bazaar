using Bazaar.Secrets;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.Leases;
using Bazaar.Server.Identity.Signing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Identity.Postgres;

/// <summary>Registers the durable identity stores. Call them before any in-memory default, so the durable store wins.</summary>
public static class IdentityPostgresServiceCollectionExtensions
{
    /// <summary>Registers <see cref="PostgresCredentialLeaseStore"/> as <see cref="ICredentialLeaseStore"/> (TryAdd).</summary>
    public static IServiceCollection AddBazaarPostgresCredentialLeases(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ICredentialLeaseStore, PostgresCredentialLeaseStore>();
        return services;
    }

    /// <summary>
    /// Registers the signing key store as <see cref="ISigningKeyStore"/> (TryAdd): the key index in Postgres and the wraps in the one
    /// secret store (doc 14 "One secret store"). Needs an <c>NpgsqlDataSource</c> and an <see cref="ISecretStore"/>; the store is not optional.
    /// </summary>
    public static IServiceCollection AddBazaarPostgresSigningKeys(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ISigningKeyIndex>(sp => new PostgresSigningKeyIndex(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<ISigningKeyStore>(sp => new SecretStoreSigningKeyStore(
            sp.GetRequiredService<ISigningKeyIndex>(),
            sp.GetRequiredService<ISecretStore>(),
            sp.GetService<TimeProvider>()));
        return services;
    }

    /// <summary>Registers <see cref="PostgresCredentialDirectory"/> as <see cref="ICredentialDirectory"/> (TryAdd). Needs an <c>NpgsqlDataSource</c>.</summary>
    public static IServiceCollection AddBazaarPostgresCredentialDirectory(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ICredentialDirectory, PostgresCredentialDirectory>();
        return services;
    }

    /// <summary>
    /// Registers the GitHub App key store as <see cref="IGitHubAppKeyStore"/> (TryAdd), over the one secret store. Needs an
    /// <see cref="ISecretStore"/>; the store is not optional. Call it before any in-memory default, so the durable store wins.
    /// </summary>
    public static IServiceCollection AddBazaarPostgresGitHubAppKeys(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IGitHubAppKeyStore>(sp => new SecretStoreGitHubAppKeyStore(sp.GetRequiredService<ISecretStore>()));
        return services;
    }
}
