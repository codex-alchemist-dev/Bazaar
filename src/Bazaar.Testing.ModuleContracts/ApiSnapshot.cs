namespace Bazaar.Testing.ModuleContracts;

/// <summary>A module API version, plain SemVer without pre-release or build parts (doc 49 section 8).</summary>
public readonly record struct ModuleApiVersion(int Major, int Minor, int Patch) : IComparable<ModuleApiVersion>
{
    public int CompareTo(ModuleApiVersion other)
    {
        var major = Major.CompareTo(other.Major);
        if (major != 0)
        {
            return major;
        }

        var minor = Minor.CompareTo(other.Minor);
        return minor != 0 ? minor : Patch.CompareTo(other.Patch);
    }

    public static bool operator <(ModuleApiVersion left, ModuleApiVersion right) => left.CompareTo(right) < 0;

    public static bool operator >(ModuleApiVersion left, ModuleApiVersion right) => left.CompareTo(right) > 0;

    public static bool operator <=(ModuleApiVersion left, ModuleApiVersion right) => left.CompareTo(right) <= 0;

    public static bool operator >=(ModuleApiVersion left, ModuleApiVersion right) => left.CompareTo(right) >= 0;

    public override string ToString() => $"{Major}.{Minor}.{Patch}";

    /// <summary>Parses <c>MAJOR.MINOR.PATCH</c>. Throws <see cref="FormatException"/> for anything else.</summary>
    public static ModuleApiVersion Parse(string text)
    {
        var parts = text.Split('.');
        if (parts.Length != 3
            || !int.TryParse(parts[0], System.Globalization.NumberStyles.None, null, out var major)
            || !int.TryParse(parts[1], System.Globalization.NumberStyles.None, null, out var minor)
            || !int.TryParse(parts[2], System.Globalization.NumberStyles.None, null, out var patch))
        {
            throw new FormatException($"Module API version '{text}' is not MAJOR.MINOR.PATCH.");
        }

        return new ModuleApiVersion(major, minor, patch);
    }
}

/// <summary>One public member of the module API, as a stable signature line, optionally marked deprecated.</summary>
public sealed record ApiMember(string Signature, bool Deprecated = false);

/// <summary>
/// The public surface of one API version. The text form is the snapshot file: a header line
/// <c>api-version: X.Y.Z</c>, then one sorted line per member, with <c>[deprecated]</c> appended when marked.
/// </summary>
public sealed class ApiSnapshot
{
    private const string _header = "api-version: ";
    private const string _deprecatedSuffix = " [deprecated]";

    public ApiSnapshot(ModuleApiVersion version, IEnumerable<ApiMember> members)
    {
        ArgumentNullException.ThrowIfNull(members);

        Version = version;
        Members = members
            .OrderBy(m => m.Signature, StringComparer.Ordinal)
            .ToList();

        var duplicates = Members.GroupBy(m => m.Signature, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (duplicates.Count > 0)
        {
            throw new ArgumentException($"Duplicate API members: {string.Join(", ", duplicates)}.", nameof(members));
        }
    }

    public ModuleApiVersion Version { get; }

    /// <summary>Members sorted by ordinal signature, so the same surface always renders the same text.</summary>
    public IReadOnlyList<ApiMember> Members { get; }

    /// <summary>Renders the snapshot file text, LF line endings, trailing newline.</summary>
    public string Render()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(_header).Append(Version).Append('\n');
        foreach (var member in Members)
        {
            sb.Append(member.Signature);
            if (member.Deprecated)
            {
                sb.Append(_deprecatedSuffix);
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }

    /// <summary>Parses snapshot file text written by <see cref="Render"/>.</summary>
    public static ApiSnapshot Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0 || !lines[0].StartsWith(_header, StringComparison.Ordinal))
        {
            throw new FormatException("Snapshot must start with 'api-version: X.Y.Z'.");
        }

        var version = ModuleApiVersion.Parse(lines[0][_header.Length..]);
        var members = lines.Skip(1).Select(line =>
        {
            var deprecated = line.EndsWith(_deprecatedSuffix, StringComparison.Ordinal);
            var signature = deprecated ? line[..^_deprecatedSuffix.Length] : line;
            return new ApiMember(signature, deprecated);
        });

        return new ApiSnapshot(version, members);
    }

    public override string ToString() => Render();
}
