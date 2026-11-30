using System.Text.RegularExpressions;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Single-owner seams (audit 2026-11-30, finding on duplicate seams; docs/design/32 and 05). A component declares the seams it owns in
/// its manifest (<c>SingleOwnerSeams</c>, Cdax.Core), and the seam list is the union of those declarations. A seam name that starts
/// with <c>I</c> and an uppercase letter is an interface seam, <c>interface:IName</c> (one non-decorator class implements it); any
/// other name is a type seam, <c>type:Name</c> (one class has that name). A seam with more than one owner is a violation, and its
/// keys are the offenders. <c>single-owner-seam-baseline.txt</c> lists the current offenders. The baseline only shrinks: a new second
/// implementation fails, and a listed entry that no longer offends fails until its line is removed. A seam declared by two manifests
/// is never baselined. The scan is regex-based, not Roslyn, so it is a ratchet rather than a proof.
/// </summary>
public sealed class SingleOwnerSeamTests
{
    private const string _baselineFile = "tests/Bazaar.Architecture.Tests/single-owner-seam-baseline.txt";

    /// <summary>A class or record declaration at the start of a line, with its modifiers and name.</summary>
    private static readonly Regex _declaration = new(
        @"^[ \t]*(?:\[[^\]\n]*\][ \t]*)*(?<mods>(?:(?:public|internal|private|protected|sealed|partial|static|abstract|file)[ \t]+)*)(?<kind>class|record)(?:[ \t]+(?:class|struct))?[ \t]+(?<name>\w+)",
        RegexOptions.CultureInvariant | RegexOptions.Multiline);

    private static readonly Regex _where = new(@"\bwhere\b", RegexOptions.CultureInvariant);
    private static readonly Regex _interfaceSeam = new(@"^I[A-Z]\w*$", RegexOptions.CultureInvariant);
    private static readonly Regex _identifier = new(@"^[A-Za-z_]\w*$", RegexOptions.CultureInvariant);
    private static readonly Regex _abstractModifier = new(@"\babstract\b", RegexOptions.CultureInvariant);

    /// <summary>True for a test source path (a Tests or tests folder, or a *.Tests project), which the seam scan skips.</summary>
    internal static bool IsTestPath(string path)
    {
        var p = path.Replace('\\', '/');
        return p.Split('/').Any(s => s.Equals("Tests", StringComparison.OrdinalIgnoreCase) || s.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The last name segment of a type reference: generic arguments, nullable marker and namespace removed.</summary>
    internal static string LastName(string typeReference)
    {
        var t = typeReference.Trim().TrimEnd('?');
        var generic = t.IndexOf('<');
        if (generic >= 0)
        {
            t = t[..generic];
        }

        return t[(t.LastIndexOf('.') + 1)..].Trim();
    }

    /// <summary>Splits a comma list at the commas outside angle brackets, parentheses, brackets and braces.</summary>
    internal static List<string> SplitTopLevel(string list)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < list.Length; i++)
        {
            switch (list[i])
            {
                case '<' or '(' or '[' or '{':
                    depth++;
                    break;
                case '>' or ')' or ']' or '}':
                    depth--;
                    break;
                case ',' when depth == 0:
                    parts.Add(list[start..i]);
                    start = i + 1;
                    break;
            }
        }

        parts.Add(list[start..]);
        return parts;
    }

    /// <summary>
    /// The class declaration header: the text after the name up to the first '{', '=&gt;' or ';' outside parentheses. A primary
    /// constructor's parameters are inside those parentheses, so multi-line headers are read whole.
    /// </summary>
    internal static string Header(string text, int start)
    {
        var depth = 0;
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;
            }
            else if (depth == 0 && (c == '{' || c == ';' || (c == '=' && i + 1 < text.Length && text[i + 1] == '>')))
            {
                return text[start..i];
            }
        }

        return text[start..];
    }

    /// <summary>The base-list type names of a declaration header (after its top-level ':', before any 'where' clause).</summary>
    internal static IEnumerable<string> BaseTypes(string header)
    {
        var scope = _where.Match(header) is { Success: true } where ? header[..where.Index] : header;
        var depth = 0;
        var colon = -1;
        for (var i = 0; i < scope.Length && colon < 0; i++)
        {
            var c = scope[i];
            if (c is '<' or '(' or '[')
            {
                depth++;
            }
            else if (c is '>' or ')' or ']')
            {
                depth--;
            }
            else if (c == ':' && depth == 0 && (i + 1 >= scope.Length || scope[i + 1] != ':') && (i == 0 || scope[i - 1] != ':'))
            {
                colon = i;
            }
        }

        if (colon < 0)
        {
            return [];
        }

        return SplitTopLevel(scope[(colon + 1)..])
            .Select(LastName)
            .Where(n => n.Length > 0);
    }

    /// <summary>The text inside the parentheses that open at <paramref name="open"/>, or null when they do not close.</summary>
    internal static string? Balanced(string text, int open)
    {
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == '(')
            {
                depth++;
            }
            else if (text[i] == ')' && --depth == 0)
            {
                return text[(open + 1)..i];
            }
        }

        return null;
    }

    /// <summary>The declared type of each parameter in a parameter list (attributes, defaults and the parameter name removed).</summary>
    internal static IEnumerable<string> ParameterTypes(string parameterList)
    {
        foreach (var raw in SplitTopLevel(parameterList))
        {
            var p = Regex.Replace(raw.Split('=')[0], @"^\s*\[[^\]]*\]\s*", string.Empty);
            var tokens = p.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length >= 2)
            {
                yield return LastName(tokens[^2]);
            }
        }
    }

    /// <summary>
    /// True when the class takes the interface in its own constructor or primary-constructor parameters. Such a class wraps the
    /// interface (a decorator) and is not a second owner of the seam.
    /// </summary>
    internal static bool IsDecorator(string text, string className, string header, string iface)
    {
        var lists = new List<string>();
        var open = header.IndexOf('(');
        if (open >= 0 && Balanced(header, open) is { } primary)
        {
            lists.Add(primary);
        }

        foreach (Match ctor in Regex.Matches(text, $@"(?:public|internal|private|protected)\s+{Regex.Escape(className)}\s*\("))
        {
            if (Balanced(text, ctor.Index + ctor.Length - 1) is { } body)
            {
                lists.Add(body);
            }
        }

        return lists.Any(l => ParameterTypes(l).Contains(iface, StringComparer.Ordinal));
    }

    /// <summary>
    /// Entry keys per seam. An interface seam collects <c>X:ClassName</c> for each non-abstract, non-static class or record that lists X
    /// in its base list and is not a decorator. A type seam collects <c>type:N:path</c> for each class or record named N.
    /// </summary>
    internal static Dictionary<string, List<string>> SeamEntries(IEnumerable<string> seams, IEnumerable<(string Path, string Text)> sources)
    {
        var entries = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var seam in seams)
        {
            entries.TryAdd(seam, []);
        }

        foreach (var (path, text) in sources)
        {
            if (IsTestPath(path))
            {
                continue;
            }

            var file = path.Replace('\\', '/');
            foreach (Match decl in _declaration.Matches(text))
            {
                var name = decl.Groups["name"].Value;
                if (entries.TryGetValue("type:" + name, out var typeList))
                {
                    typeList.Add($"type:{name}:{file}");
                }

                var mods = decl.Groups["mods"].Value;
                if (_abstractModifier.IsMatch(mods) || mods.Contains("static", StringComparison.Ordinal))
                {
                    continue;
                }

                var header = Header(text, decl.Index + decl.Length);
                foreach (var iface in BaseTypes(header))
                {
                    if (entries.TryGetValue("interface:" + iface, out var list) && !IsDecorator(text, name, header, iface))
                    {
                        list.Add($"{iface}:{name}");
                    }
                }
            }
        }

        return entries;
    }

    /// <summary>Offender keys: every entry of a seam that has more than one owner, in name order.</summary>
    internal static IEnumerable<string> SeamOffenders(IEnumerable<string> seams, IEnumerable<(string Path, string Text)> sources) =>
        SeamEntries(seams, sources)
            .Where(e => e.Value.Count > 1)
            .SelectMany(e => e.Value)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

    /// <summary>The seam key used by <see cref="SeamEntries"/>: <c>interface:IName</c> for an interface seam, <c>type:Name</c> otherwise.</summary>
    internal static string SeamKey(string seam) => _interfaceSeam.IsMatch(seam) ? "interface:" + seam : "type:" + seam;

    /// <summary>The distinct seam keys of a claim list, in name order.</summary>
    internal static IEnumerable<string> SeamKeys(IEnumerable<(string Project, string Seam)> claims) =>
        claims.Select(c => SeamKey(c.Seam)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);

    /// <summary>
    /// Seams declared by more than one project, with those projects in claim order. A seam must have one owner manifest, so each entry
    /// is a violation (and is never baselined).
    /// </summary>
    internal static Dictionary<string, List<string>> DuplicateSeamOwners(IEnumerable<(string Project, string Seam)> claims)
    {
        var owners = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (project, seam) in claims)
        {
            if (!owners.TryGetValue(seam, out var list))
            {
                list = [];
                owners[seam] = list;
            }

            if (!list.Contains(project, StringComparer.Ordinal))
            {
                list.Add(project);
            }
        }

        return owners
            .Where(kv => kv.Value.Count > 1)
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
    }

    /// <summary>
    /// Declared seams that match no real declaration in the sources: an interface seam needs an <c>interface IName</c>, a type seam
    /// needs a <c>class</c>, <c>record</c> or <c>struct</c> named that. A name that is not a C# identifier is reported too.
    /// </summary>
    internal static IEnumerable<string> UnresolvedSeams(IEnumerable<string> seams, IEnumerable<(string Path, string Text)> sources)
    {
        var texts = sources.Select(s => s.Text).ToArray();
        foreach (var seam in seams.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (!_identifier.IsMatch(seam))
            {
                yield return $"{seam}: not a C# identifier";
                continue;
            }

            var kind = _interfaceSeam.IsMatch(seam) ? "interface" : "class|record|struct";
            var declaration = new Regex($@"\b(?:{kind})\s+{Regex.Escape(seam)}\b", RegexOptions.CultureInvariant);
            if (!texts.Any(declaration.IsMatch))
            {
                yield return $"{seam}: no {(_interfaceSeam.IsMatch(seam) ? "interface" : "class, record or struct")} of that name in src";
            }
        }
    }

    private static IEnumerable<(string Project, string Seam)> DeclaredClaims() =>
        ComponentManifestScan.SeamClaims(ProductionSources());

    private static IEnumerable<(string Path, string Text)> ProductionSources() =>
        ArchitectureRules.SourceFiles(
            Directory.EnumerateDirectories(Path.Combine(RepoPaths.Root, "src"))
                .Where(d => !Path.GetFileName(d).EndsWith(".Tests", StringComparison.Ordinal)))
        .Where(s => !IsTestPath(s.Path));

    /// <summary>
    /// Where a seam's type may be declared: src, plus the external submodules (a seam can be an interface from a dependency, such as
    /// the passkey verifier in Module.Identity). Test sources are excluded.
    /// </summary>
    private static IEnumerable<(string Path, string Text)> DeclarationSources() =>
        ProductionSources().Concat(
            ArchitectureRules.SourceFiles(
                Directory.EnumerateDirectories(Path.Combine(RepoPaths.Root, "external"))
                    .Where(d => !Path.GetFileName(d).EndsWith(".Tests", StringComparison.Ordinal)))
            .Where(s => !IsTestPath(s.Path)));

    private static HashSet<string> Baseline() =>
        File.ReadAllLines(Path.Combine(RepoPaths.Root, _baselineFile))
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<string> CurrentOffenders() => SeamOffenders(SeamKeys(DeclaredClaims()), ProductionSources());

    /// <summary>A second owner for a seam is a new violation unless its entry is already in the baseline.</summary>
    [Fact]
    public void No_new_single_owner_seam_offender()
    {
        var baseline = Baseline();
        var added = CurrentOffenders().Where(o => !baseline.Contains(o)).ToArray();

        Assert.True(
            added.Length == 0,
            "A seam declared in a component manifest (SingleOwnerSeams) must have one owner. Merge the second implementation into the existing one (or make it a "
            + "decorator that takes the interface). New offenders:\n" + string.Join('\n', added));
    }

    /// <summary>The baseline must only shrink. An entry that no longer offends needs its line removed.</summary>
    [Fact]
    public void Single_owner_seam_baseline_has_no_stale_entries()
    {
        var current = CurrentOffenders().ToHashSet(StringComparer.Ordinal);
        var stale = Baseline().Where(b => !current.Contains(b)).Order(StringComparer.Ordinal).ToArray();

        Assert.True(
            stale.Length == 0,
            "Remove these lines from tests/Bazaar.Architecture.Tests/single-owner-seam-baseline.txt (no longer offend):\n"
            + string.Join('\n', stale));
    }

    /// <summary>A seam is declared by one manifest only. Two manifests that both claim it fail, and the message names both projects.</summary>
    [Fact]
    public void Each_seam_has_one_owner_manifest()
    {
        var duplicates = DuplicateSeamOwners(DeclaredClaims());

        Assert.True(
            duplicates.Count == 0,
            "A seam may be declared in one component manifest only. Seams declared by more than one project:\n"
            + string.Join('\n', duplicates.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}: {string.Join(", ", kv.Value)}")));
    }

    /// <summary>Every declared seam names a real interface (for an I-prefixed seam) or class, record or struct in src or external, so a typo fails.</summary>
    [Fact]
    public void Every_declared_seam_matches_a_real_declaration()
    {
        var unresolved = UnresolvedSeams(DeclaredClaims().Select(c => c.Seam), DeclarationSources()).ToArray();

        Assert.True(
            unresolved.Length == 0,
            "Fix the SingleOwnerSeams names in the component manifests (a seam must name a type in src or external):\n" + string.Join('\n', unresolved));
    }

    /// <summary>Seeded self-check: two implementations violate, one implementation and a decorator are clean, and same-named types violate.</summary>
    [Fact]
    public void Seeded_predicate_flags_second_owner_and_ignores_decorators()
    {
        var sources = new (string Path, string Text)[]
        {
            ("src/Bazaar.Seeded/One.cs", "public sealed class One : IDup { }"),
            ("src/Bazaar.Seeded/Two.cs", "public sealed partial class Two(\n    IOtherThing other)\n    : IDup,\n        IElse\n{\n}"),
            ("src/Bazaar.Seeded/Wrap.cs", "public sealed class Wrap(IDup inner) : IDup { }"),
            ("src/Bazaar.Seeded/Base.cs", "public abstract class Base : IDup { }"),
            ("src/Bazaar.Seeded/Solo.cs", "public sealed class Solo : ISolo { }"),
            ("src/Bazaar.Seeded/SoloCache.cs", "public sealed class SoloCache(ISolo inner) : ISolo { }"),
            ("src/Bazaar.Seeded/Dupe.cs", "public class Dupe { }"),
            ("src/Bazaar.Other/Dupe.cs", "internal sealed record Dupe(int X);"),
            ("src/Bazaar.Seeded.Tests/Fake.cs", "public sealed class Test : IDup { }"),
        };

        Assert.Equal(
            ["IDup:One", "IDup:Two", "type:Dupe:src/Bazaar.Other/Dupe.cs", "type:Dupe:src/Bazaar.Seeded/Dupe.cs"],
            SeamOffenders(["interface:IDup", "interface:ISolo", "type:Dupe"], sources).ToArray());

        Assert.Equal(["IDup:One", "IDup:Two"], SeamOffenders(["interface:IDup"], sources).ToArray());
        Assert.Empty(SeamOffenders(["interface:ISolo"], sources));
        Assert.Equal(new List<string> { "IDup:Solo" }, SeamEntries(["interface:IDup"], [("src/Bazaar.Seeded/Solo.cs", "public sealed class Solo : IDup { }")])["interface:IDup"]);
        Assert.Empty(SeamEntries(["interface:IDup"], [("src/Bazaar.Seeded/Wrap.cs", "public sealed class Wrap(IDup inner) : IDup { }")])["interface:IDup"]);

        Assert.Equal("interface:IDup", SeamKey("IDup"));
        Assert.Equal("type:TurnRunner", SeamKey("TurnRunner"));
        Assert.Equal("type:Item", SeamKey("Item"));
    }

    /// <summary>Seeded self-check: manifest seam claims are read, a seam declared by two projects is reported, and a typo does not resolve.</summary>
    [Fact]
    public void Seeded_manifests_declare_seams_that_must_resolve_and_have_one_owner()
    {
        const string manifestA = """
            public static ComponentManifest ManifestDefinition { get; } = new(
                Id: "seeded-a",
                Version: "0.1.0",
                Kind: ComponentKind.Feature,
                DependsOn: [],
                Provides: ["feature:seeded-a"],
                Description: "Seeded.",
                SingleOwnerSeams: ["IDup", "Widget"]);
            """;
        const string manifestB = """
            public static ComponentManifest ManifestDefinition { get; } = new(
                Id: "seeded-b",
                Version: "0.1.0",
                Kind: ComponentKind.Feature,
                DependsOn: [],
                Provides: ["feature:seeded-b"],
                SingleOwnerSeams: ["IDup", "IMissng"]);
            """;
        var sources = new (string Path, string Text)[]
        {
            ("src/Bazaar.Seeded.A/A.cs", manifestA),
            ("src/Bazaar.Seeded.B/B.cs", manifestB),
            ("src/Bazaar.Seeded.A/Impl.cs", "public sealed class Impl : IDup { }\npublic sealed record Widget(int X);"),
            ("src/Bazaar.Seeded.A/IDup.cs", "public interface IDup { }"),
        };

        var claims = ComponentManifestScan.SeamClaims(sources).ToArray();
        Assert.Equal(
            [("Bazaar.Seeded.A", "IDup"), ("Bazaar.Seeded.A", "Widget"), ("Bazaar.Seeded.B", "IDup"), ("Bazaar.Seeded.B", "IMissng")],
            claims);

        Assert.Equal(["Bazaar.Seeded.A", "Bazaar.Seeded.B"], DuplicateSeamOwners(claims)["IDup"]);
        Assert.Single(DuplicateSeamOwners(claims));

        Assert.Equal(["IMissng: no interface of that name in src"], UnresolvedSeams(["IDup", "Widget", "IMissng"], sources).ToArray());
        Assert.Equal(
            ["Widget: no class, record or struct of that name in src"],
            UnresolvedSeams(["Widget"], [("src/Bazaar.Seeded.A/Other.cs", "public sealed class Other { }")]).ToArray());
        Assert.Equal(["Bad-Name: not a C# identifier"], UnresolvedSeams(["Bad-Name"], sources).ToArray());
        Assert.Empty(UnresolvedSeams(["IDup", "Widget"], sources));
    }
}
