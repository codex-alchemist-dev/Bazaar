using System.Security.Cryptography;
using Bazaar.Server.StatusIncidents.Abstractions;

namespace Bazaar.Server.StatusIncidents.Sink.FileSystem;

/// <summary>
/// Writes the snapshot to a directory (doc 77 section 7.3). Each file is written to a temporary name and renamed into place, files
/// whose hash already matches are skipped (idempotent), and <c>index.html</c> goes last so a reader never sees a page ahead of its
/// data. An operator points any static host (a mounted share, a synced folder, a reverse proxy) at the directory. A path that is rooted,
/// has a dot segment or resolves outside the directory is refused. Errors come back as short codes, never exception text.
/// </summary>
public sealed class FileSystemStatusSink(string directory) : IStatusSink
{
    public const string SinkId = "filesystem";
    private const string _indexPath = "index.html";

    public string Id => SinkId;

    public SinkCapabilities Capabilities { get; } = new(RetainsHistory: false, SupportsDelete: true, SupportsAtomicSwap: false, MaxFileBytes: 64L * 1024 * 1024, MaxFiles: 1000);

    public ValueTask<SinkProbeResult> ProbeAsync(CancellationToken ct)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var probe = Path.Combine(directory, ".probe-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return ValueTask.FromResult(new SinkProbeResult(true));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return ValueTask.FromResult(new SinkProbeResult(false, "io-error"));
        }
    }

    public async ValueTask<SinkPublishResult> PublishAsync(SnapshotBundle bundle, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        var root = Path.GetFullPath(directory);
        var ordered = bundle.Files.Where(f => f.Path != _indexPath).Concat(bundle.Files.Where(f => f.Path == _indexPath)).ToList();
        var targets = new List<(SnapshotFile File, string Path)>();
        foreach (var file in ordered)
        {
            if (Resolve(root, file.Path) is not { } target)
            {
                return new SinkPublishResult(false, 0, 0, "bad-path");
            }

            if (file.Bytes.Length > Capabilities.MaxFileBytes)
            {
                return new SinkPublishResult(false, 0, 0, "too-large");
            }

            targets.Add((file, target));
        }

        var written = 0;
        var skipped = 0;
        try
        {
            Directory.CreateDirectory(root);
            foreach (var (file, target) in targets)
            {
                ct.ThrowIfCancellationRequested();
                if (File.Exists(target) && SameHash(target, file.Sha256))
                {
                    skipped++;
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var temp = target + ".tmp-" + Guid.NewGuid().ToString("N");
                await File.WriteAllBytesAsync(temp, file.Bytes.ToArray(), ct).ConfigureAwait(false);
                File.Move(temp, target, overwrite: true);
                written++;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new SinkPublishResult(false, written, skipped, "io-error");
        }

        return new SinkPublishResult(true, written, skipped);
    }

    private static bool SameHash(string path, string sha256)
    {
        using var stream = File.OpenRead(path);
        return string.Equals(Convert.ToHexStringLower(SHA256.HashData(stream)), sha256, StringComparison.Ordinal);
    }

    /// <summary>The full target path, or null when the relative path is rooted, has a dot segment, a backslash or escapes the directory.</summary>
    private static string? Resolve(string root, string relative)
    {
        if (string.IsNullOrEmpty(relative) || Path.IsPathRooted(relative) || relative.Contains('\\', StringComparison.Ordinal)
            || relative.Split('/').Any(s => s is "" or "." or ".."))
        {
            return null;
        }

        var full = Path.GetFullPath(Path.Combine(root, relative));
        return full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? full : null;
    }
}
