using Bazaar.Server.Vault.Links;
using Bazaar.Server.Vault.Search;

namespace Bazaar.Server.Vault.Index;

/// <summary>
/// The read side of the Vault index that the Constellation's Vault graph needs (doc 19: the Vault and the Constellation are two
/// views of one knowledge graph). The Vault component provides the implementation over Postgres; core depends only on this.
/// </summary>
public interface IVaultGraphIndex
{
    /// <summary>Lists the indexed documents of one Vault.</summary>
    Task<IReadOnlyList<VaultIndexEntry>> ListEntriesAsync(Guid vaultId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The ids of the documents <paramref name="caller"/> may read, by the Vault's access rule (doc 18, "Access"). The default
    /// fails closed: the owner gets every document and anyone else none, so an index that cannot apply the rule cannot leak.
    /// </summary>
    async Task<IReadOnlyList<Guid>> ListReadableDocIdsAsync(Guid vaultId, VaultCaller caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (!caller.IsOwner)
        {
            return [];
        }

        var entries = await ListEntriesAsync(vaultId, cancellationToken).ConfigureAwait(false);
        return entries.Select(entry => entry.DocId).ToArray();
    }

    /// <summary>Lists the resolved wiki-links between documents of one Vault, as (source, target) document ids.</summary>
    Task<IReadOnlyList<(Guid SrcDoc, Guid TargetDoc)>> ListResolvedLinksAsync(Guid vaultId, CancellationToken cancellationToken = default);
}
