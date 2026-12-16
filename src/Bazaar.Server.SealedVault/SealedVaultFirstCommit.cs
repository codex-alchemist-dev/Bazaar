using Bazaar.Server.Git;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.SealedVault;

/// <summary>
/// Makes sure the Vault exists and has one commit, at every start, through the sealed git provider, so a new Vault is sealed from its first
/// write and no plaintext copy is ever made outside the mount (doc 61 "Vault adoption"). A Vault that already has a commit is left alone.
/// Runs only when the host names a writer identity (<c>Memory:Vault:WriterName</c> and <c>WriterEmail</c>), because the commit needs one.
/// </summary>
public sealed class SealedVaultFirstCommit(IGitProvider git, SealedVaultOptions options, GitIdentity writer) : IHostedService
{
    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await git.EnsureRepositoryAsync(options.RepoPath, cancellationToken).ConfigureAwait(false);
        try
        {
            await git.ResolveCommitAsync(options.RepoPath, "HEAD", cancellationToken).ConfigureAwait(false);
            return;
        }
        catch (ArgumentException)
        {
            // No commit yet: make the first one below.
        }

        var index = Path.Combine(options.RepoPath, "Index.md");
        if (!File.Exists(index))
        {
            await File.WriteAllTextAsync(index, "# Vault\n\nThe Vault of this install. Agent memory is under `agents/`.\n", cancellationToken).ConfigureAwait(false);
        }

        await git.CommitAsync(options.RepoPath, "Create the Vault\n", writer, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
