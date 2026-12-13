using System.Security.Cryptography;

namespace Bazaar.Server.InstanceBundle;

/// <summary>File helpers shared by backup and restore: hashing, private folders and a copy that keeps each file's mode.</summary>
internal static class BundleFiles
{
    /// <summary>Top-level data root folders a bundle never copies: the database (the base set holds it), logs, local backups, and the Vault (its own bundle).</summary>
    public static readonly string[] SkippedDataRootFolders = ["pg", "logs", "backups", "vault-mount", "ops", "kodo"];

    public static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
    }

    /// <summary>Creates a folder (and parents) readable by its owner only on Unix; elsewhere the default access applies.</summary>
    public static void CreatePrivateDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            return;
        }

        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent))
        {
            CreatePrivateDirectory(parent);
        }

        Directory.CreateDirectory(path);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>Copies every file under <paramref name="source"/> into <paramref name="destination"/>, skipping top-level folders named in <paramref name="skipTopLevel"/>. Returns the relative paths copied.</summary>
    public static List<string> CopyTree(string source, string destination, IReadOnlyCollection<string> skipTopLevel, CancellationToken ct)
    {
        var copied = new List<string>();
        if (!Directory.Exists(source))
        {
            return copied;
        }

        // Empty folders are part of an install too (blobs/uploads, sealed/); the manifest lists files, so they are copied here and not checked.
        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            var relativeDirectory = Path.GetRelativePath(source, directory);
            if (!skipTopLevel.Contains(relativeDirectory.Split(Path.DirectorySeparatorChar, 2)[0], StringComparer.Ordinal))
            {
                CreatePrivateDirectory(Path.Combine(destination, relativeDirectory));
            }
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            if (Path.GetFileName(file) is "scope.lock" or "scope.lease")
            {
                // OS lock files of a sealed scope (doc 61): held by the running host, never data.
                continue;
            }

            var relative = Path.GetRelativePath(source, file);
            var top = relative.Split(Path.DirectorySeparatorChar, 2)[0];
            if (skipTopLevel.Contains(top, StringComparer.Ordinal) && relative.Contains(Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                continue;
            }

            var target = Path.Combine(destination, relative);
            CreatePrivateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: false);
            copied.Add(relative);
        }

        return copied;
    }

    /// <summary>True when the folder is missing or holds nothing at all.</summary>
    public static bool IsEmpty(string path) => !Directory.Exists(path) || !Directory.EnumerateFileSystemEntries(path).Any();
}
