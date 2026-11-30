using Cdax.Kodo.Sentinel;

namespace Bazaar.Kodo.Sentinel;

/// <summary>
/// The sentinel's file seam over the runtime root (doc 46 sections 6.2 and 6.3). Root files are the pointer files and the probation
/// marker; a name that is not a plain file name is refused, so a caller cannot reach outside the root. A replace writes a temp file
/// in the same directory, flushes it, then renames it over the target, which is atomic on one volume (<c>rename(2)</c>, and
/// <c>MoveFileEx</c> with replace on Windows, both through <see cref="File.Move(string, string, bool)"/>).
/// </summary>
public sealed class DirectorySentinelFileStore(string runtimeRoot) : ISentinelFileStore
{
    private const string _tempSuffix = ".tmp";

    private readonly string _root = Path.GetFullPath(runtimeRoot);

    /// <inheritdoc />
    public byte[]? ReadRootFile(string name)
    {
        string path = RootPath(name);
        return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, ReadOnlyMemory<byte>> ReadSlot(string slotId)
    {
        string slot = SlotPath(slotId);
        if (!Directory.Exists(slot))
        {
            throw new DirectoryNotFoundException($"Slot '{slotId}' does not exist.");
        }

        var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
        foreach (string file in Directory.EnumerateFiles(slot, "*", SearchOption.AllDirectories))
        {
            // A link inside a slot could point outside it, so it is never followed: it is read as missing, and the manifest check then fails.
            if (new FileInfo(file).LinkTarget is not null)
            {
                continue;
            }

            string relative = Path.GetRelativePath(slot, file).Replace('\\', '/');
            files[relative] = File.ReadAllBytes(file);
        }

        return files;
    }

    /// <inheritdoc />
    public void ReplaceRootFile(string name, ReadOnlyMemory<byte> bytes)
    {
        string target = RootPath(name);
        string temp = target + _tempSuffix;
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes.Span);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temp, target, overwrite: true);
    }

    /// <inheritdoc />
    public void DeleteRootFile(string name)
    {
        string path = RootPath(name);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private string RootPath(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) || name is "." or "..")
        {
            throw new ArgumentException("A root file name must be a plain file name.", nameof(name));
        }

        return Path.Combine(_root, name);
    }

    private string SlotPath(string slotId)
    {
        if (string.IsNullOrWhiteSpace(slotId) || slotId != Path.GetFileName(slotId) || slotId is "." or "..")
        {
            throw new ArgumentException("A slot id must be a plain directory name.", nameof(slotId));
        }

        return Path.Combine(_root, slotId);
    }
}
