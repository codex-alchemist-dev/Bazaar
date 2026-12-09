using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Playtest.Abstractions;

namespace Bazaar.Server.Playtest.Host;

/// <summary>
/// Stable content hash of the guest project tree (doc 26 section 7): SHA-256 over entries sorted by relative path, each carrying the path, the
/// size and the file's own SHA-256. Ignored names are skipped. A tree over the file or byte cap is refused, not hashed partially, because a
/// partial hash could not prove the run left the project alone.
/// </summary>
public sealed class GuestProjectHasher(IPlaytestGuestProvider provider, PlaytestHostSettings settings) : IProjectHasher
{
    private readonly PlaytestHostSettings _settings = settings.Validated();

    public async Task<string> HashAsync(string buildRef, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(buildRef);
        var guest = await provider.GetGuestAsync(buildRef, cancellationToken);
        using var total = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var files = 0;
        long bytes = 0;
        var pending = new Stack<string>();
        pending.Push(string.Empty);

        // Depth-first with sorted siblings, so the visiting order is the same on every run.
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            var entries = (await guest.ListAsync(dir, cancellationToken)).OrderBy(e => e.Name, StringComparer.Ordinal).ToList();
            var subdirs = new List<string>();
            foreach (var entry in entries)
            {
                if (Ignored(entry))
                {
                    continue;
                }

                var path = dir.Length == 0 ? entry.Name : dir + "/" + entry.Name;
                if (entry.IsDirectory)
                {
                    subdirs.Add(path);
                    continue;
                }

                if (++files > _settings.MaxHashedFiles)
                {
                    throw new PlaytestHostException($"The project has more than {_settings.MaxHashedFiles} files to hash.");
                }

                bytes += entry.Size;
                if (bytes > _settings.MaxHashedBytes)
                {
                    throw new PlaytestHostException($"The project is larger than {_settings.MaxHashedBytes} bytes to hash.");
                }

                await using var stream = await guest.OpenReadAsync(path, cancellationToken);
                var fileHash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken));
                total.AppendData(Encoding.UTF8.GetBytes($"{path.Length}:{path}|{entry.Size}|{fileHash}\n"));
            }

            // Pushed in reverse so the smallest name pops first. Files of this directory were folded in before its children,
            // and the order is a pure function of the tree.
            for (var i = subdirs.Count - 1; i >= 0; i--)
            {
                pending.Push(subdirs[i]);
            }
        }

        return Convert.ToHexStringLower(total.GetHashAndReset());
    }

    private bool Ignored(PlaytestGuestEntry entry)
    {
        foreach (var pattern in _settings.HashIgnore)
        {
            if (pattern.EndsWith('/'))
            {
                if (entry.IsDirectory && string.Equals(entry.Name, pattern[..^1], StringComparison.Ordinal))
                {
                    return true;
                }
            }
            else if (pattern.StartsWith('*') && !entry.IsDirectory && entry.Name.EndsWith(pattern[1..], StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
