using System.Text.RegularExpressions;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Reads the Cdax.Core <c>ComponentManifest</c> declarations in src source text, by regex. A manifest is the static
/// <c>ManifestDefinition</c> initialiser or a <c>new ComponentManifest(...)</c> call, and its facts (<c>Provides</c>,
/// <c>EnabledByDefault</c>) are read from the named arguments inside its parentheses. The scan is a ratchet, not a parser.
/// </summary>
internal static partial class ComponentManifestScan
{
    /// <summary>The argument list of each manifest initialiser: <c>ManifestDefinition { get; } = new(</c> or <c>new ComponentManifest(</c>.</summary>
    [GeneratedRegex(@"\bManifestDefinition\b\s*\{[^}]*\}\s*=\s*new\s*(?:ComponentManifest\s*)?\(|\bnew\s+ComponentManifest\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex InitialiserOpen();

    /// <summary>A <c>EnabledByDefault: false</c> named argument.</summary>
    [GeneratedRegex(@"\bEnabledByDefault\s*:\s*false\b", RegexOptions.CultureInvariant)]
    private static partial Regex DisabledByDefault();

    /// <summary>The bracketed list of a <c>Provides:</c> named argument.</summary>
    [GeneratedRegex(@"\bProvides\s*:\s*\[([^\]]*)\]", RegexOptions.CultureInvariant)]
    private static partial Regex ProvidesList();

    /// <summary>The bracketed list of a <c>SingleOwnerSeams:</c> named argument.</summary>
    [GeneratedRegex(@"\bSingleOwnerSeams\s*:\s*\[([^\]]*)\]", RegexOptions.CultureInvariant)]
    private static partial Regex SeamList();

    /// <summary>A double-quoted string literal.</summary>
    [GeneratedRegex(@"""([^""\r\n]*)""", RegexOptions.CultureInvariant)]
    private static partial Regex StringLiteral();

    /// <summary>The argument text of every manifest initialiser in one source file.</summary>
    internal static IEnumerable<string> ManifestBodies(string text)
    {
        foreach (Match open in InitialiserOpen().Matches(text))
        {
            if (SingleOwnerSeamTests.Balanced(text, open.Index + open.Length - 1) is { } body)
            {
                yield return body;
            }
        }
    }

    /// <summary>True when the manifest argument text sets <c>EnabledByDefault: false</c>, which makes its component optional.</summary>
    internal static bool IsOptionalBody(string body) => DisabledByDefault().IsMatch(body);

    /// <summary>True when any manifest in one source file is optional.</summary>
    internal static bool DeclaresOptional(string text) => ManifestBodies(text).Any(IsOptionalBody);

    /// <summary>
    /// The contract names in a manifest argument text's <c>Provides</c> list. A literal joined to a computed value with <c>+</c>
    /// (for example <c>"gateway:adapter:" + WireName</c>) is only a prefix of a name known at run time, so it is not read as a contract.
    /// </summary>
    internal static IEnumerable<string> ProvidesOf(string body) =>
        ProvidesList().Matches(body).SelectMany(m => StringLiteral().Matches(m.Groups[1].Value)
            .Where(lit => !m.Groups[1].Value[(lit.Index + lit.Length)..].TrimStart().StartsWith('+')))
            .Select(m => m.Groups[1].Value);

    /// <summary>The seam names in a manifest argument text's <c>SingleOwnerSeams</c> list (string literals only).</summary>
    internal static IEnumerable<string> SeamsOf(string body) =>
        SeamList().Matches(body).SelectMany(m => StringLiteral().Matches(m.Groups[1].Value))
            .Select(lit => lit.Groups[1].Value);

    /// <summary>The src project a source path belongs to: the folder under <c>src/</c>, or null for a path outside src.</summary>
    internal static string? ProjectOf(string path)
    {
        var parts = path.Replace('\\', '/').Split('/');
        return parts.Length > 2 && parts[0] == "src" ? parts[1] : null;
    }

    /// <summary>Src projects that declare an optional manifest (<c>EnabledByDefault: false</c>).</summary>
    internal static HashSet<string> OptionalProjects(IEnumerable<(string Path, string Text)> sources) =>
        sources
            .Where(s => ProjectOf(s.Path) is not null && DeclaresOptional(s.Text))
            .Select(s => ProjectOf(s.Path)!)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>Each (project, seam) pair declared by a manifest <c>SingleOwnerSeams</c> list in src.</summary>
    internal static IEnumerable<(string Project, string Seam)> SeamClaims(IEnumerable<(string Path, string Text)> sources)
    {
        foreach (var (path, text) in sources)
        {
            if (ProjectOf(path) is not { } project)
            {
                continue;
            }

            foreach (var body in ManifestBodies(text))
            {
                foreach (var seam in SeamsOf(body))
                {
                    yield return (project, seam);
                }
            }
        }
    }

    /// <summary>Each (project, contract) claim made by a manifest <c>Provides</c> list in src.</summary>
    internal static IEnumerable<(string Project, string Contract)> ProvidesClaims(IEnumerable<(string Path, string Text)> sources)
    {
        foreach (var (path, text) in sources)
        {
            if (ProjectOf(path) is not { } project)
            {
                continue;
            }

            foreach (var body in ManifestBodies(text))
            {
                foreach (var contract in ProvidesOf(body))
                {
                    yield return (project, contract);
                }
            }
        }
    }
}
