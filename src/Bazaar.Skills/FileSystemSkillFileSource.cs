namespace Bazaar.Skills;

/// <summary>
/// Reads <c>skills/&lt;name&gt;/</c> from the Vault working tree (doc 18: the Vault git repo is the source of truth). It only reads bytes.
/// Nothing in a skill folder is ever executed or loaded as code. Symbolic links are skipped, so a link cannot reach outside the folder.
/// </summary>
public sealed class FileSystemSkillFileSource(string vaultRoot) : ISkillFileSource
{
    private readonly string _skillsRoot = Path.Combine(Path.GetFullPath(vaultRoot), "skills");

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> ListNamesAsync(CancellationToken cancellationToken)
    {
        if (!Directory.Exists(_skillsRoot))
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }

        IReadOnlyList<string> names = Directory.EnumerateDirectories(_skillsRoot)
            .Select(d => Path.GetFileName(d))
            .Where(n => SkillDigest.IsValidName(n))
            .Order(StringComparer.Ordinal)
            .ToList();
        return Task.FromResult(names);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SkillFile>?> ReadAsync(string name, long maxFileBytes, int maxFiles, CancellationToken cancellationToken)
    {
        if (!SkillDigest.IsValidName(name))
        {
            return null;
        }

        var root = Path.Combine(_skillsRoot, name);
        if (!Directory.Exists(root))
        {
            return null;
        }

        var files = new List<SkillFile>();
        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var info = new FileInfo(path);
            if (info.LinkTarget is not null)
            {
                continue;
            }

            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (relative.StartsWith(".git/", StringComparison.Ordinal))
            {
                continue;
            }

            var buffer = new byte[Math.Min(info.Length, maxFileBytes + 1)];
            await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                await stream.ReadExactlyAsync(buffer, cancellationToken).ConfigureAwait(false);
            }

            files.Add(new SkillFile(relative, buffer));
            if (files.Count > maxFiles)
            {
                break;
            }
        }

        return files;
    }
}
