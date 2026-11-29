using System.Text.Json;
using Cdax.Backup;

namespace Bazaar.Server.Components.Backup.Offsite;

/// <summary>
/// Offsite store in a local or mounted folder (doc 33, <c>backup.offsite_target = directory</c>). Each upload becomes one
/// snapshot folder under <paramref name="root"/>, named by a new id, with the same cookie-profile rules as restic and a small
/// sidecar that <see cref="ListAsync"/> reads back. A failed upload removes its partial folder, so no half snapshot is listed.
/// </summary>
public sealed class DirectoryBackupTarget(string root, bool includeCookieProfiles, TimeProvider time, string name = "directory") : IBackupTarget
{
    /// <summary>File name of the snapshot sidecar, written inside each snapshot folder.</summary>
    public const string SidecarName = "bazaar-offsite-snapshot.json";

    /// <summary>The file rules applied to every upload.</summary>
    public BackupFileFilter FileFilter { get; } = new(includeCookieProfiles);

    public string Name => name;

    public async Task<OffsiteSnapshot> PutDirectoryAsync(string localDirectory, IReadOnlyList<string> tags, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tags);
        if (!Directory.Exists(localDirectory))
            throw new DirectoryNotFoundException("Offsite source directory is missing.");

        Directory.CreateDirectory(root);
        var id = Guid.CreateVersion7().ToString("N");
        var destination = Path.Combine(root, id);
        var takenAt = time.GetUtcNow();
        try
        {
            Directory.CreateDirectory(destination);
            foreach (var relative in FileFilter.SelectIncludedFiles(localDirectory))
            {
                ct.ThrowIfCancellationRequested();
                var source = Path.Combine(localDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
                var target = Path.Combine(destination, relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await using var input = File.OpenRead(source);
                await using var output = File.Create(target);
                await input.CopyToAsync(output, ct).ConfigureAwait(false);
            }

            var sidecar = new SnapshotSidecar(id, takenAt, tags.ToArray());
            await File.WriteAllTextAsync(Path.Combine(destination, SidecarName), JsonSerializer.Serialize(sidecar), ct).ConfigureAwait(false);
        }
        catch
        {
            if (Directory.Exists(destination))
                Directory.Delete(destination, recursive: true);
            throw;
        }

        return new OffsiteSnapshot(id, takenAt, tags);
    }

    public Task<IReadOnlyList<OffsiteSnapshot>> ListAsync(CancellationToken ct)
    {
        IReadOnlyList<OffsiteSnapshot> empty = [];
        if (!Directory.Exists(root))
            return Task.FromResult(empty);

        var list = new List<OffsiteSnapshot>();
        foreach (var folder in Directory.EnumerateDirectories(root))
        {
            ct.ThrowIfCancellationRequested();
            var sidecarPath = Path.Combine(folder, SidecarName);
            if (!File.Exists(sidecarPath))
                continue;
            var sidecar = JsonSerializer.Deserialize<SnapshotSidecar>(File.ReadAllText(sidecarPath))
                ?? throw new InvalidDataException("Offsite snapshot sidecar is empty.");
            list.Add(new OffsiteSnapshot(sidecar.Id, sidecar.TakenAt, sidecar.Tags));
        }

        IReadOnlyList<OffsiteSnapshot> newestFirst = list.OrderByDescending(s => s.TakenAt).ToList();
        return Task.FromResult(newestFirst);
    }

    private sealed record SnapshotSidecar(string Id, DateTimeOffset TakenAt, string[] Tags);
}
