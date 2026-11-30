namespace Bazaar.Server.Vault.Reads;

/// <summary>
/// Reads one Markdown page from the Vault's main checkout by path (doc 18, "Page reads"). This is the trusted server-side read for
/// modules that own a Vault area, such as Souls reading <c>agents/&lt;agent-id&gt;/charter.md</c>. It applies no per-caller access
/// rule: callers read their own area and never pass a path that came from an agent. Agent-facing reads go through search and
/// <c>VaultAccess</c>.
/// </summary>
public interface IVaultPageReader
{
    /// <summary>
    /// The full file text (front matter included, line endings as stored), or null when the page does not exist.
    /// </summary>
    /// <exception cref="ArgumentException">The path is not a relative <c>.md</c> path with '/' separators inside the Vault.</exception>
    Task<string?> ReadPageAsync(string path, CancellationToken cancellationToken);
}
