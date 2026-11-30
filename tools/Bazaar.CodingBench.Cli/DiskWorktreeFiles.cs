using Bazaar.Server.CodingEdit;

namespace Bazaar.CodingBench.Cli;

/// <summary>A worktree on local disk as the edit tools' <see cref="IWorktreeFiles"/> port. Paths are worktree-relative with forward slashes.</summary>
internal sealed class DiskWorktreeFiles(string root) : IWorktreeFiles
{
    private readonly string _root = Path.GetFullPath(root);

    public string Root => _root;

    private string Full(string relative)
    {
        var full = Path.GetFullPath(Path.Combine(_root, relative));
        return full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal) || full == _root
            ? full
            : throw new InvalidOperationException("path leaves the worktree");
    }

    public async Task<WorktreeFile?> ReadAsync(string relativePath, CancellationToken ct)
    {
        var full = Full(relativePath);
        if (!File.Exists(full))
        {
            return null;
        }

        var bytes = await File.ReadAllBytesAsync(full, ct);
        return new WorktreeFile(bytes, ContentHash.Sha256Hex(bytes));
    }

    public Task<string?> ResolveRealPathAsync(string relativePath, CancellationToken ct)
    {
        var full = Full(relativePath);
        var info = new FileInfo(full);
        return Task.FromResult<string?>(info.LinkTarget is null ? relativePath : null);
    }

    public async Task WriteAsync(string relativePath, byte[] content, string sha256, CancellationToken ct)
    {
        var full = Full(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temp = full + ".tmp-" + Guid.NewGuid().ToString("N");
        await File.WriteAllBytesAsync(temp, content, ct);
        File.Move(temp, full, overwrite: true);
    }

    public Task<bool> ExistsAsync(string relativePath, CancellationToken ct) => Task.FromResult(File.Exists(Full(relativePath)));

    public Task DeleteAsync(string relativePath, CancellationToken ct)
    {
        var full = Full(relativePath);
        if (File.Exists(full))
        {
            File.Delete(full);
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<string>> ListAsync(string relativeDirectory, CancellationToken ct)
    {
        var dir = relativeDirectory.Length == 0 ? _root : Full(relativeDirectory);
        if (!Directory.Exists(dir))
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }

        IReadOnlyList<string> files = Directory
            .EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(_root, f).Replace('\\', '/'))
            .Where(f => !f.Contains("__pycache__/", StringComparison.Ordinal) && !f.StartsWith(".git/", StringComparison.Ordinal))
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToList();
        return Task.FromResult(files);
    }
}
