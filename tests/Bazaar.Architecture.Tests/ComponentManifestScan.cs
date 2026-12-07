using System.Text.RegularExpressions;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Reads the Cdax.Core <c>ComponentManifest</c> declarations in src source text, by regex. A manifest is a
/// <c>ComponentManifest</c> property initialiser (<c>ManifestDefinition</c>, <c>Manifest</c> or any name) or a <c>new ComponentManifest(...)</c> call, and its facts (<c>Provides</c>,
/// <c>EnabledByDefault</c>) are read from the named arguments inside its parentheses. The scan is a ratchet, not a parser.
/// </summary>
internal static partial class ComponentManifestScan
{
    /// <summary>The argument list of each manifest initialiser: <c>ManifestDefinition { get; } = new(</c> or <c>new ComponentManifest(</c>.</summary>
    [GeneratedRegex(@"\b(?:ManifestDefinition|ComponentManifest\s+\w+)\b\s*\{[^}]*\}\s*=\s*new\s*(?:ComponentManifest\s*)?\(|\bnew\s+ComponentManifest\s*\(", RegexOptions.CultureInvariant)]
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

    /// <summary>The <c>Description:</c> named argument, and the <c>Tags:</c> named argument, of a manifest argument text.</summary>
    [GeneratedRegex(@"\bDescription\s*:\s*", RegexOptions.CultureInvariant)]
    private static partial Regex DescriptionArg();

    /// <summary>The <c>Tags:</c> named argument's value, up to its opening bracket.</summary>
    [GeneratedRegex(@"\bTags\s*:\s*", RegexOptions.CultureInvariant)]
    private static partial Regex TagsArg();

    /// <summary>A string literal at the start of a text, with its escaped content, and a <c>+</c> after it when it is joined to a computed value.</summary>
    [GeneratedRegex(@"^""((?:[^""\\\r\n]|\\.)*)""(\s*\+)?", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingLiteral();

    /// <summary>A tag must be lowercase kebab-case: a letter, then letters, digits or hyphens.</summary>
    internal const string TagPattern = "^[a-z][a-z0-9-]*$";

    /// <summary>The longest Description a manifest may carry, in characters.</summary>
    internal const int MaxDescriptionLength = 200;

    private static readonly Regex _tag = new(TagPattern, RegexOptions.CultureInvariant);

    /// <summary>Decodes the common C# escapes of a string literal's content (<c>\"</c>, <c>\\</c>, <c>\n</c>, <c>\t</c>).</summary>
    internal static string Unescape(string literal) =>
        Regex.Replace(literal, @"\\(.)", m => m.Groups[1].Value switch
        {
            "n" => "\n",
            "t" => "\t",
            var c => c,
        });

    /// <summary>
    /// The problems with a manifest's <c>Description</c> and <c>Tags</c> named arguments. A plain string literal is checked (non-empty,
    /// at most <see cref="MaxDescriptionLength"/> characters, one line, not ending in a stray quote or backslash). A literal joined to a
    /// computed value with <c>+</c>, or a const or other expression, counts as present and is not checked. A tag that is a literal must
    /// match <see cref="TagPattern"/>. An empty or missing list is a problem.
    /// </summary>
    internal static IEnumerable<string> MetadataProblems(string body)
    {
        var description = DescriptionArg().Match(body);
        if (!description.Success || IsNullValue(body, description))
        {
            yield return "missing Description";
        }
        else if (LeadingLiteral().Match(body[(description.Index + description.Length)..]) is { Success: true } literal && !literal.Groups[2].Success)
        {
            var value = Unescape(literal.Groups[1].Value);
            if (value.Trim().Length == 0)
            {
                yield return "empty Description";
            }

            if (value.Contains('\n') || value.Contains('\r'))
            {
                yield return "Description is not one line";
            }
            else if (value.Length > MaxDescriptionLength)
            {
                yield return $"Description is {value.Length} characters (max {MaxDescriptionLength})";
            }

            if (value.EndsWith('"') || value.EndsWith('\\'))
            {
                yield return "Description ends with a stray quote or escape";
            }
        }

        var tags = TagsArg().Match(body);
        if (!tags.Success || IsNullValue(body, tags))
        {
            yield return "missing Tags";
            yield break;
        }

        var rest = body[(tags.Index + tags.Length)..];
        if (!rest.StartsWith('['))
        {
            yield break;
        }

        var open = tags.Index + tags.Length;
        var list = Balanced(body, open, '[', ']') ?? string.Empty;
        var items = SingleOwnerSeamTests.SplitTopLevel(list).Select(i => i.Trim()).Where(i => i.Length > 0).ToArray();
        if (items.Length == 0)
        {
            yield return "empty Tags";
            yield break;
        }

        foreach (var item in items)
        {
            if (LeadingLiteral().Match(item) is { Success: true } tag && tag.Length == item.Length)
            {
                var name = Unescape(tag.Groups[1].Value);
                if (!_tag.IsMatch(name))
                {
                    yield return $"tag \"{name}\" is not lowercase kebab-case";
                }
            }
        }
    }

    /// <summary>True when a named argument's value is the literal <c>null</c>, which counts as absent.</summary>
    private static bool IsNullValue(string body, Match arg) =>
        body[(arg.Index + arg.Length)..].StartsWith("null", StringComparison.Ordinal)
        && (body.Length == arg.Index + arg.Length + 4 || !char.IsLetterOrDigit(body[arg.Index + arg.Length + 4]));

    /// <summary>The text inside the brackets that open at <paramref name="open"/> (the first character of the list), or null when they do not close.</summary>
    private static string? Balanced(string text, int open, char left, char right)
    {
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == left)
            {
                depth++;
            }
            else if (text[i] == right && --depth == 0)
            {
                return text[(open + 1)..i];
            }
        }

        return null;
    }

    /// <summary>
    /// Src projects with a manifest whose metadata fails, and the problems of each (distinct, in the order found). A project with several
    /// manifests offends if any manifest fails.
    /// </summary>
    internal static Dictionary<string, List<string>> MetadataProblemsByProject(IEnumerable<(string Path, string Text)> sources)
    {
        var problems = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (path, text) in sources)
        {
            if (ProjectOf(path) is not { } project || SingleOwnerSeamTests.IsTestPath(path))
            {
                continue;
            }

            foreach (var body in ManifestBodies(text))
            {
                foreach (var problem in MetadataProblems(body))
                {
                    if (!problems.TryGetValue(project, out var list))
                    {
                        list = [];
                        problems[project] = list;
                    }

                    if (!list.Contains(problem, StringComparer.Ordinal))
                    {
                        list.Add(problem);
                    }
                }
            }
        }

        return problems;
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
