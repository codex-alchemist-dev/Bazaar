using Bazaar.Server.Vault.Links;

namespace Bazaar.Server.Vault.Index;

/// <summary>
/// The read side of the Vault index that the Constellation's Vault graph needs (doc 19: the Vault and the Constellation are two
/// views of one knowledge graph). The Vault component provides the implementation over Postgres; core depends only on this.
/// </summary>
public interface IVaultGraphIndex
{
    /// <summary>Lists the indexed documents of one Vault.</summary>
    Task<IReadOnlyList<VaultIndexEntry>> ListEntriesAsync(Guid vaultId, CancellationToken cancellationToken = default);

    /// <summary>Lists the resolved wiki-links between documents of one Vault, as (source, target) document ids.</summary>
    Task<IReadOnlyList<(Guid SrcDoc, Guid TargetDoc)>> ListResolvedLinksAsync(Guid vaultId, CancellationToken cancellationToken = default);
}
