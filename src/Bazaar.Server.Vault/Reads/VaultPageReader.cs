using Bazaar.Server.Vault.Reads;

namespace Bazaar.Server.Vault.Reads;

/// <summary>Reads pages from the Vault's main checkout (doc 18, "Page reads"). Read-only: it never writes or commits.</summary>
public sealed class VaultPageReader : IVaultPageReader
{
    private readonly string _root;

    /// <param name="repoPath">The main checkout path of the Vault repository.</param>
    public VaultPageReader(string repoPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repoPath);
        _root = Path.GetFullPath(repoPath);
    }

    /// <inheritdoc />
    public async Task<string?> ReadPageAsync(string path, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (path.Contains('\\', StringComparison.Ordinal) || Path.IsPathRooted(path) || !path.EndsWith(".md", StringComparison.Ordinal)
            || path.Split('/').Any(s => s is "" or "." or ".."))
        {
            throw new ArgumentException("The path must be a relative .md path with '/' separators and no '..'.", nameof(path));
        }

        var full = Path.GetFullPath(Path.Combine(_root, path));
        var rootWithSeparator = _root.EndsWith(Path.DirectorySeparatorChar) ? _root : _root + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootWithSeparator, StringComparison.Ordinal))
        {
            throw new ArgumentException("The path leaves the Vault.", nameof(path));
        }

        return File.Exists(full) ? await File.ReadAllTextAsync(full, cancellationToken).ConfigureAwait(false) : null;
    }
}
