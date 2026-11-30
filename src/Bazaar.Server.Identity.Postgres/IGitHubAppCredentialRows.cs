namespace Bazaar.Server.Identity.Postgres;

/// <summary>
/// One sealed GitHub App record: the AES-GCM output (ciphertext then tag), its nonce, and the id of the install-scope data key that
/// sealed it. The record holds no plaintext App id or key.
/// </summary>
/// <param name="AgentId">The agent that owns the App.</param>
/// <param name="Sealed">The ciphertext followed by the 16-byte GCM tag.</param>
/// <param name="Nonce">The 12-byte GCM nonce.</param>
/// <param name="DekId">The install-scope data key that sealed the record.</param>
public sealed record GitHubAppCredentialRow(string AgentId, byte[] Sealed, byte[] Nonce, Guid DekId);

/// <summary>Row storage for sealed GitHub App records (the <c>credential</c> table, kind <c>app_key</c>, service <c>github_app</c>).</summary>
public interface IGitHubAppCredentialRows
{
    /// <summary>Returns the live record for the agent, or null when the agent has none.</summary>
    ValueTask<GitHubAppCredentialRow?> GetActiveAsync(string agentId, CancellationToken cancellationToken);

    /// <summary>Marks the agent's live record rotated and stores the new one, in one transaction.</summary>
    /// <param name="row">The new sealed record.</param>
    /// <param name="replacedAt">The time the old record is retired.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    ValueTask ReplaceActiveAsync(GitHubAppCredentialRow row, DateTimeOffset replacedAt, CancellationToken cancellationToken);

    /// <summary>The agent ids that have an active row, for the copy into the secret store.</summary>
    ValueTask<IReadOnlyList<string>> ListActiveAgentsAsync(CancellationToken cancellationToken);

    /// <summary>Records that the active row of the agent was copied into the secret store and read back. The row itself is untouched.</summary>
    ValueTask MarkCopiedAsync(string agentId, DateTimeOffset copiedAt, CancellationToken cancellationToken);
}
