namespace Bazaar.Server.Vault.Search;

/// <summary>Hybrid Vault search (doc 18, "Search"), as the abstraction other modules (Memory) depend on.</summary>
public interface IVaultSearchService
{
    Task<VaultSearchResult> SearchAsync(VaultSearchQuery query, CancellationToken cancellationToken);

    /// <summary>Returns the body of one block the caller may read, or null when it is absent or not readable.</summary>
    Task<string?> FetchBodyAsync(Guid vaultId, Guid docId, int ordinal, VaultCaller caller, CancellationToken cancellationToken);
}
