using Bazaar.Secrets;
using Bazaar.Server.Identity.GitHubApp;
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
        services.TryAddSingleton<ISigningKeyStore, PostgresSigningKeyStore>();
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
        services.AddHostedService(sp => sp.GetService<ISecretStore>() is { } secrets
            ? new LegacyGitHubAppKeyCopyService(
                new LegacyGitHubAppKeyCopier(sp.GetRequiredService<IGitHubAppCredentialRows>(), sp.GetRequiredService<SealedGitHubAppKeyStore>(), new SecretStoreGitHubAppKeyStore(secrets), sp.GetService<TimeProvider>()),
                sp.GetRequiredService<ILogger<LegacyGitHubAppKeyCopyService>>())
            : new LegacyGitHubAppKeyCopyService(null, sp.GetRequiredService<ILogger<LegacyGitHubAppKeyCopyService>>()));
        return services;
    }
}
