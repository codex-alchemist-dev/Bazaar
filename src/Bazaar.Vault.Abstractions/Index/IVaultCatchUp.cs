namespace Bazaar.Server.Vault.Index;

/// <summary>Brings the Vault index up to a commit. The Vault indexer (the Vault provider's index) implements it in production.</summary>
public interface IVaultCatchUp
{
    /// <summary>Indexes the repository at <paramref name="headCommit"/> for <paramref name="vaultId"/>.</summary>
    Task<VaultIndexResult> CatchUpAsync(Guid vaultId, string repoPath, string headCommit, CancellationToken cancellationToken = default);
}
