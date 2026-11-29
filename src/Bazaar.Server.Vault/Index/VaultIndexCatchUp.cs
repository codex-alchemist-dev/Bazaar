using Bazaar.Server.Git;
using Bazaar.Server.Vault.Data;
using Bazaar.Server.Vault.Links;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Vault.Index;

/// <summary>
/// Registers the Vault indexer behind <see cref="IVaultCatchUp"/>. A host that runs a Vault step (setup, or the Constitution seed) calls
/// this before it composes the step, so the step itself only depends on the Vault contract. Services use TryAdd. It needs the shared
/// <see cref="NpgsqlDataSource"/> and an <see cref="IGitProvider"/> from a git provider.
/// </summary>
public static class VaultIndexCatchUpServiceCollectionExtensions
{
    /// <summary>Adds <see cref="VaultIndexer"/> and <see cref="IVaultCatchUp"/>. Nothing is resolved here.</summary>
    public static IServiceCollection AddVaultIndexCatchUp(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(sp => new VaultIndexer(
            sp.GetRequiredService<IGitProvider>(),
            new VaultIndexRepository(sp.GetRequiredService<NpgsqlDataSource>()),
            new VaultStateRepository(sp.GetRequiredService<NpgsqlDataSource>()),
            new VaultCommitRepository(sp.GetRequiredService<NpgsqlDataSource>()),
            VaultAmbiguousLinkPolicy.Warn));
        services.TryAddSingleton<IVaultCatchUp>(sp => new VaultIndexerCatchUp(sp.GetRequiredService<VaultIndexer>()));
        return services;
    }
}

/// <summary><see cref="IVaultCatchUp"/> over the Vault indexer.</summary>
public sealed class VaultIndexerCatchUp(VaultIndexer indexer) : IVaultCatchUp
{
    /// <inheritdoc />
    public Task<VaultIndexResult> CatchUpAsync(Guid vaultId, string repoPath, string headCommit, CancellationToken cancellationToken = default) =>
        indexer.CatchUpAsync(vaultId, repoPath, headCommit, cancellationToken);
}
