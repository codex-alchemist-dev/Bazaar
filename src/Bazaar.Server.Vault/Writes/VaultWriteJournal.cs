using System.Text;

namespace Bazaar.Server.Vault.Writes;

/// <summary>
/// Remembers what a Vault write changed in the main checkout, so a failed commit can put every touched path back as it
/// was. Without it, a decision file or a half-moved document would stay in the working tree and the next commit (which
/// stages the whole checkout) would sweep it in. A path is recorded before its first change.
/// </summary>
internal sealed class VaultWriteJournal
{
    private readonly Dictionary<string, byte[]?> _originals = new(StringComparer.Ordinal);
    private readonly List<string> _createdDirectories = [];

    /// <summary>Records the current content of <paramref name="fullPath"/> (or its absence). Call before changing the path.</summary>
    public void Track(string fullPath)
    {
        if (_originals.ContainsKey(fullPath))
        {
            return;
        }

        _originals[fullPath] = File.Exists(fullPath) ? File.ReadAllBytes(fullPath) : null;
    }

    /// <summary>Creates the directory, remembering each level it had to create so a rollback can remove it again.</summary>
    public void CreateDirectory(string directory)
    {
        var missing = new List<string>();
        for (var current = directory; !string.IsNullOrEmpty(current) && !Directory.Exists(current); current = Path.GetDirectoryName(current))
        {
            missing.Add(current);
        }

        Directory.CreateDirectory(directory);
        _createdDirectories.AddRange(missing);
    }

    /// <summary>
    /// Restores every tracked path to its recorded content and removes directories this write created. Every path is
    /// attempted; any failure is collected and thrown together, because a partial rollback must be treated as unsafe.
    /// </summary>
    public void Rollback()
    {
        var failures = new List<Exception>();
        foreach (var (path, original) in _originals)
        {
            try
            {
                if (original is null)
                {
                    if (File.Exists(path))
                    {
                        File.Delete(path);
                    }
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllBytes(path, original);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add(ex);
            }
        }

        // Deepest first (the list is built deepest first per call), and only when empty, so nothing a person put there is removed.
        foreach (var directory in _createdDirectories)
        {
            try
            {
                if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                {
                    Directory.Delete(directory);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add(ex);
            }
        }

        // Verify, so a silent partial restore cannot pass.
        foreach (var (path, original) in _originals)
        {
            var restored = original is null
                ? !File.Exists(path)
                : File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(original);
            if (!restored)
            {
                failures.Add(new IOException($"The path '{path}' could not be restored."));
            }
        }

        if (failures.Count > 0)
        {
            throw new AggregateException("The rollback of a failed Vault write did not complete.", failures);
        }
    }

    /// <summary>The tracked paths relative to <paramref name="repoPath"/>, '/' separated, for resetting the index.</summary>
    public IReadOnlyList<string> RelativePaths(string repoPath) =>
        [.. _originals.Keys.Select(p => Path.GetRelativePath(repoPath, p).Replace('\\', '/'))];

    /// <summary>Writes UTF-8 text without a byte order mark, tracking the path first.</summary>
    public async Task WriteTextAsync(string fullPath, string text, CancellationToken ct)
    {
        Track(fullPath);
        await File.WriteAllTextAsync(fullPath, text, new UTF8Encoding(false), ct);
    }
}
