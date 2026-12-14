using Bazaar.Degradation;
using Bazaar.Server.Git;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Vault.Index;

/// <summary>
/// Brings the Vault index up to the Vault repository's HEAD when the server starts (doc 18, "Indexing": <c>vault_state.indexed_commit</c>
/// lets startup catch up). A repository that is missing or has no commit yet is skipped, because there is nothing to index. A failed
/// catch-up stops the start with its error: the index state moves only on success, so the next start or commit retries it.
/// </summary>
public sealed class VaultIndexStartupCatchUp(IVaultCatchUp catchUp, IGitProvider git, Guid vaultId, string repoPath) : IHostedService
{
    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!Directory.Exists(repoPath))
        {
            return;
        }

        string head;
        try
        {
            head = await git.ResolveCommitAsync(repoPath, "HEAD", cancellationToken).ConfigureAwait(false);
        }
        catch (ArgumentException)
        {
            // An empty repository has no HEAD yet; the first landed commit starts the index.
            return;
        }
        catch (PartUnavailableException)
        {
            // The sealed Vault is unavailable (no git engine or mount root): the index waits, and the start goes on (degrade, never fail).
            return;
        }

        await catchUp.CatchUpAsync(vaultId, repoPath, head, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
