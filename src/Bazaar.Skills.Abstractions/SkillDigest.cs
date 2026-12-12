using System.Security.Cryptography;
using System.Text;

namespace Bazaar.Skills;

/// <summary>
/// The digest of a skill folder (doc 99 section 3.1): SHA-256 over a canonical listing of <c>path:sha256</c> lines, sorted by path
/// (ordinal), each ending in a newline. Any changed, added, removed or renamed file gives a new digest. Paths use '/' and are relative
/// to <c>skills/&lt;name&gt;/</c>.
/// </summary>
public static partial class SkillDigest
{
    /// <summary>The file that holds the skill's instructions.</summary>
    public const string EntryFile = "SKILL.md";

    /// <summary>Computes the digest as 64 lower-case hex characters.</summary>
    /// <exception cref="ArgumentException">A path is empty, absolute, has a backslash, a '..' or '.' segment, or repeats.</exception>
    public static string Compute(IEnumerable<SkillFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        return FromFileHashes(files.Select(f => new KeyValuePair<string, string>(f.Path, Convert.ToHexStringLower(SHA256.HashData(f.Content)))));
    }

    /// <summary>
    /// The same digest from each file's path and lower-case hex SHA-256, for a reader that holds the hashes but not every byte (the owner's client
    /// checks that the files it was served hash to the digest it signs, doc 99 section 3.8).
    /// </summary>
    /// <exception cref="ArgumentException">A path is not safe or repeats, or a hash is not 64 lower-case hex characters.</exception>
    public static string FromFileHashes(IEnumerable<KeyValuePair<string, string>> fileHashes)
    {
        ArgumentNullException.ThrowIfNull(fileHashes);
        var lines = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (path, sha) in fileHashes)
        {
            if (!IsSafePath(path))
            {
                throw new ArgumentException($"Skill file path '{path}' is not a safe relative path.", nameof(fileHashes));
            }

            if (sha is not { Length: 64 } || !sha.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f'))
            {
                throw new ArgumentException($"The hash of '{path}' is not 64 lower-case hex characters.", nameof(fileHashes));
            }

            if (!lines.TryAdd(path, sha))
            {
                throw new ArgumentException($"Skill file path '{path}' appears twice.", nameof(fileHashes));
            }
        }

        var listing = new StringBuilder();
        foreach (var (path, sha) in lines)
        {
            listing.Append(path).Append(':').Append(sha).Append('\n');
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(listing.ToString())));
    }

    /// <summary>True for a non-empty relative path with '/' separators and no '.', '..' or empty segment.</summary>
    public static bool IsSafePath(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Contains('\\') || path.Contains('\0') || path[0] == '/')
        {
            return false;
        }

        foreach (var segment in path.Split('/'))
        {
            if (segment.Length == 0 || segment is "." or "..")
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>True for a skill name: 1 to 64 characters of lower-case letters, digits and '-', starting with a letter or digit.</summary>
    public static bool IsValidName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 64 || !char.IsAsciiLetterLower(name[0]) && !char.IsAsciiDigit(name[0]))
        {
            return false;
        }

        foreach (var c in name)
        {
            if (!char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '-')
            {
                return false;
            }
        }

        return true;
    }
}
