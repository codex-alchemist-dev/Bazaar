using Bazaar.Secrets;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.GitLab;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Identity.Leases;
using Bazaar.Server.Identity.Signing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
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

    /// <summary>Registers <see cref="PostgresSigningKeyStore"/> as <see cref="ISigningKeyStore"/> (TryAdd). Needs an <c>NpgsqlDataSource</c>.</summary>
    public static IServiceCollection AddBazaarPostgresSigningKeys(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(sp => new PostgresSigningKeyStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<ISigningKeyIndex>(sp => new PostgresSigningKeyIndex(sp.GetRequiredService<NpgsqlDataSource>()));
        // The wraps in the secret store (and the index kek_id) move off a retained KEK generation in the re-wrap pass (doc 14). The legacy
        // soul_dek rows are covered by PostgresSoulDekRewrapStore. Without a secret store this store lists nothing.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IKekRewrapStore, SecretStoreSigningKeyRewrapStore>(
            sp => new SecretStoreSigningKeyRewrapStore(sp.GetRequiredService<NpgsqlDataSource>(), sp.GetService<ISecretStore>())));
        // With the secret store on, the signing key wraps live in it and the legacy soul_dek rows are only copied across (doc 14
        // "One secret store"). With it off (Bazaar:Secrets:Enabled=false) the legacy table stays the store.
        services.TryAddSingleton<ISigningKeyStore>(sp => sp.GetService<ISecretStore>() is { } secrets
            ? new SecretStoreSigningKeyStore(sp.GetRequiredService<ISigningKeyIndex>(), secrets, sp.GetService<TimeProvider>())
            : sp.GetRequiredService<PostgresSigningKeyStore>());
        services.AddHostedService(sp => new LegacySigningKeyCopyService(
            sp.GetService<ISecretStore>() is { } secrets
                ? new LegacySigningKeyCopier(sp.GetRequiredService<PostgresSigningKeyStore>(), sp.GetRequiredService<PostgresSigningKeyStore>(), sp.GetRequiredService<ISigningKeyIndex>(), secrets, sp.GetService<TimeProvider>())
                : null,
            sp.GetRequiredService<ILogger<LegacySigningKeyCopyService>>()));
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
    /// Registers the durable, KEK-sealed GitHub App key store as <see cref="IGitHubAppKeyStore"/> (TryAdd). Needs an
    /// <c>NpgsqlDataSource</c>, an <see cref="IKekProvider"/> and an <see cref="ISoulDekStore"/> in the container. Call it before any
    /// in-memory default, so the durable store wins.
    /// </summary>
    public static IServiceCollection AddBazaarPostgresGitHubAppKeys(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IGitHubAppCredentialRows>(sp => new PostgresGitHubAppCredentialRows(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton(sp => new SealedGitHubAppKeyStore(
            sp.GetRequiredService<IKekProvider>(),
            sp.GetRequiredService<ISoulDekStore>(),
            sp.GetRequiredService<IGitHubAppCredentialRows>(),
            sp.GetService<TimeProvider>()));
        // With the secret store on, App keys live in it and the legacy sealed rows are only copied across (doc 14 "One secret store").
        // With it off (Bazaar:Secrets:Enabled=false) the legacy sealed store stays the reader.
        services.TryAddSingleton<IGitHubAppKeyStore>(sp => sp.GetService<ISecretStore>() is { } secrets
            ? new SecretStoreGitHubAppKeyStore(secrets)
            : sp.GetRequiredService<SealedGitHubAppKeyStore>());
        // GitLab tokens have no legacy rows: they exist only in the secret store (doc 14 "GitLab access tokens"). With it off, none is served.
        services.AddSingleton<IGitLabKeyStore>(sp => sp.GetService<ISecretStore>() is { } secrets
            ? new SecretStoreGitLabKeyStore(secrets, sp.GetService<TimeProvider>())
            : UnavailableGitLabKeyStore.Instance);
        services.AddHostedService(sp => sp.GetService<ISecretStore>() is { } secrets
            ? new LegacyGitHubAppKeyCopyService(
                new LegacyGitHubAppKeyCopier(sp.GetRequiredService<IGitHubAppCredentialRows>(), sp.GetRequiredService<SealedGitHubAppKeyStore>(), new SecretStoreGitHubAppKeyStore(secrets), sp.GetService<TimeProvider>()),
                sp.GetRequiredService<ILogger<LegacyGitHubAppKeyCopyService>>())
            : new LegacyGitHubAppKeyCopyService(null, sp.GetRequiredService<ILogger<LegacyGitHubAppKeyCopyService>>()));
        return services;
    }
}
