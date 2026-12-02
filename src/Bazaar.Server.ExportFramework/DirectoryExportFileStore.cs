namespace Bazaar.Server.ExportFramework;

/// <summary>
/// Keeps run files in a directory, one folder per run id. Paths are checked again here, so a path that escapes the run folder
/// is refused whatever the caller did (defence in depth behind the registry's own check). The blob store seam
/// (<c>Bazaar.Server.Blobs.Abstractions</c>) offers no write contract yet, so a blob-backed store is a later provider (doc 76 section 5.4).
/// </summary>
public sealed class DirectoryExportFileStore(string root) : IExportFileStore
{
    private readonly string _root = Path.GetFullPath(root);

    /// <inheritdoc />
    public ValueTask<Stream> CreateAsync(Guid runId, string path, CancellationToken ct)
    {
        var full = Resolve(runId, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        Stream stream = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
        return ValueTask.FromResult(stream);
    }

    /// <inheritdoc />
    public ValueTask<Stream?> OpenReadAsync(Guid runId, string path, CancellationToken ct)
    {
        var full = Resolve(runId, path);
        Stream? stream = File.Exists(full)
            ? new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan)
            : null;
        return ValueTask.FromResult(stream);
    }

    /// <inheritdoc />
    public ValueTask DeleteRunAsync(Guid runId, CancellationToken ct)
    {
        var folder = RunFolder(runId);
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<bool> IsReachableAsync(CancellationToken ct)
    {
        try
        {
            Directory.CreateDirectory(_root);
            var probe = Path.Combine(_root, ".probe-" + Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return ValueTask.FromResult(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ValueTask.FromResult(false);
        }
    }

    private string RunFolder(Guid runId) => Path.Combine(_root, runId.ToString("N"));

    private string Resolve(Guid runId, string path)
    {
        if (!ExportPaths.IsSafe(path))
        {
            throw new ArgumentException("The export path is not a safe relative path.", nameof(path));
        }

        var folder = RunFolder(runId);
        var full = Path.GetFullPath(Path.Combine(folder, path));
        if (!full.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new ArgumentException("The export path escapes the run folder.", nameof(path));
        }

        return full;
    }
}

/// <summary>The rule for a file path inside a run: relative, forward slashes, no empty, <c>.</c> or <c>..</c> segment, no drive or control character.</summary>
internal static class ExportPaths
{
    public static bool IsSafe(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 512 || path[0] == '/' || path.Contains('\\', StringComparison.Ordinal)
            || path.Contains(':', StringComparison.Ordinal) || path.Any(char.IsControl))
        {
            return false;
        }

        return path.Split('/').All(segment => segment.Length > 0 && segment is not "." and not "..");
    }
}
