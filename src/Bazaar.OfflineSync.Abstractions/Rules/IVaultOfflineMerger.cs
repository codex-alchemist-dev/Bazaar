namespace Bazaar.Server.OfflineSync.Rules;

/// <summary>
/// The Vault module's side of the offline Vault commit merge. Implemented by the Vault module through this seam; the
/// offline module never implements git itself (doc 56 section 5, item 8).
/// </summary>
public interface IVaultOfflineMerger
{
    /// <summary>Lands or refuses one push intent.</summary>
    /// <param name="intent">The push intent.</param>
    /// <param name="cancellationToken">Cancels the merge.</param>
    /// <returns>The merge result.</returns>
    ValueTask<VaultMergeResult> MergeAsync(VaultPushIntent intent, CancellationToken cancellationToken);
}
