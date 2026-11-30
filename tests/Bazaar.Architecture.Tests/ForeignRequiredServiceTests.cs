using System.Text.RegularExpressions;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Module principle (owner, 2026-11-30): every module works to the extent it can without its dependencies
/// (docs/design/BAZAAR-COMPONENTS.md section 4.3). A module that calls <c>GetRequiredService&lt;T&gt;</c> for a type another module
/// owns crashes when that module is absent. It may do so only when the owner is in its manifest <c>DependsOn</c>, or when the same
/// file declares the need with <c>typeof(T)</c> (the degrade helpers in <c>Bazaar.Degradation.Abstractions</c> take the needs as types).
/// The baseline is empty on purpose: there is no list of allowed sites. The scan is a ratchet by regex over source text, not a parser.
/// </summary>
public sealed partial class ForeignRequiredServiceTests
{
    /// <summary>The projects that compose modules and so legitimately resolve across all of them.</summary>
    private static readonly HashSet<string> _namedHosts =
        new(StringComparer.Ordinal) { "Bazaar.Server.Host", "Bazaar.Server.Setup.Host", "Bazaar.Admin", "Bazaar.Server" };

    [GeneratedRegex(@"\b(?:public|internal)\s+(?:sealed\s+|static\s+|abstract\s+|partial\s+|readonly\s+)*(?:class|interface|record(?:\s+struct)?|struct|enum)\s+([A-Z]\w*)", RegexOptions.CultureInvariant)]
    private static partial Regex Declaration();

    [GeneratedRegex(@"\bGetRequiredService\s*<\s*([\w.]+?)(?:<[^>]*>)?\s*>", RegexOptions.CultureInvariant)]
    private static partial Regex RequiredCall();

    /// <summary>A source file: its src project, repo-relative path and text.</summary>
    internal sealed record Source(string Project, string Path, string Text);

    /// <summary>What the scan knows about a module project: manifest ids and the ids it hard-depends on.</summary>
    internal sealed record ModuleFacts(HashSet<string> Ids, HashSet<string> Hard);

    /// <summary>True when the text names the type in a <c>typeof(...)</c>, with or without a namespace in front of it.</summary>
    internal static bool DeclaredAsNeed(string text, string typeName) =>
        Regex.IsMatch(text, @"typeof\(\s*(?:[\w.]+\.)?" + Regex.Escape(typeName) + @"\s*\)", RegexOptions.CultureInvariant);

    /// <summary>
    /// True when a manifest id names the module that a project belongs to: the project name without <c>Bazaar.</c>, <c>Server.</c> and the
    /// provider or contract suffix, lower-cased with no dots, starts with the id without hyphens. An owner project that has no manifest of
    /// its own (its types are registered by a module in another project) is matched this way.
    /// </summary>
    internal static bool IdMatchesProject(string id, string project) =>
        Normalised(project).StartsWith(id.Replace("-", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);

    /// <summary>A project name without <c>Bazaar.</c>, <c>Server.</c>, provider or contract suffix and dots, lower-cased.</summary>
    private static string Normalised(string project)
    {
        var name = Family(project);
        foreach (var prefix in new[] { "Bazaar.Server.", "Bazaar." })
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal))
            {
                name = name[prefix.Length..];
                break;
            }
        }

        return name.Replace(".", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
    }

    /// <summary>Two projects of one module family: one normalised name starts with the other (<c>Constellation</c> and <c>Constellation.Postgres</c>).</summary>
    internal static bool SameFamily(string a, string b)
    {
        var (left, right) = (Normalised(a), Normalised(b));
        return left.StartsWith(right, StringComparison.Ordinal) || right.StartsWith(left, StringComparison.Ordinal);
    }

    /// <summary>
    /// True when a project is a module project: it declares a manifest, or a manifest id names it. A plain library with no manifest
    /// and no matching id (a shared helper project) is not another module, so using its types is not a cross-module call.
    /// </summary>
    private static bool IsModuleProject(string project, Dictionary<string, ModuleFacts> facts, HashSet<string> allIds) =>
        facts.ContainsKey(project) || facts.ContainsKey(Family(project)) || allIds.Any(id => IdMatchesProject(id, project));

    /// <summary>The project family a project belongs to: the project itself, or the name without a provider or contract suffix.</summary>
    internal static string Family(string project)
    {
        foreach (var suffix in new[] { ".Abstractions", ".Postgres", ".Contracts" })
        {
            if (project.EndsWith(suffix, StringComparison.Ordinal))
            {
                return project[..^suffix.Length];
            }
        }

        return project;
    }

    /// <summary>The manifest ids and hard dependency ids declared in each project's source.</summary>
    internal static Dictionary<string, ModuleFacts> ManifestFacts(IReadOnlyList<Source> sources)
    {
        var facts = new Dictionary<string, ModuleFacts>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            foreach (var body in ComponentManifestScan.ManifestBodies(source.Text))
            {
                var entry = facts.TryGetValue(source.Project, out var existing)
                    ? existing
                    : facts[source.Project] = new ModuleFacts(new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
                if (IdLiteral().Match(body) is { Success: true } id)
                {
                    entry.Ids.Add(id.Groups[1].Value);
                }

                if (DependsList().Match(body) is { Success: true } depends)
                {
                    foreach (Match literal in StringLiteral().Matches(depends.Groups[1].Value))
                    {
                        entry.Hard.Add(literal.Groups[1].Value);
                    }
                }
            }
        }

        return facts;
    }

    [GeneratedRegex(@"(?:\bId\s*:\s*|^\s*)""([^""\r\n]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex IdLiteral();

    [GeneratedRegex(@"\bDependsOn\s*:\s*\[([^\]]*)\]", RegexOptions.CultureInvariant)]
    private static partial Regex DependsList();

    [GeneratedRegex(@"""([^""\r\n]*)""", RegexOptions.CultureInvariant)]
    private static partial Regex StringLiteral();

    /// <summary>
    /// Every <c>GetRequiredService&lt;T&gt;</c> in module code for a type owned by another module that is not a declared hard
    /// dependency and not declared as a need in the same file. Each result reads <c>path:line T (owner project)</c>.
    /// </summary>
    internal static IEnumerable<string> Violations(
        IReadOnlyList<Source> sources,
        IReadOnlyDictionary<string, HashSet<string>> reachableProjects)
    {
        var declaredIn = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            foreach (Match match in Declaration().Matches(source.Text))
            {
                if (!declaredIn.TryGetValue(match.Groups[1].Value, out var set))
                {
                    declaredIn[match.Groups[1].Value] = set = new HashSet<string>(StringComparer.Ordinal);
                }

                set.Add(source.Project);
            }
        }

        var facts = ManifestFacts(sources);
        var allIds = facts.Values.SelectMany(f => f.Ids).ToHashSet(StringComparer.Ordinal);
        foreach (var source in sources.Where(s => !_namedHosts.Contains(s.Project) && !s.Project.StartsWith("Bazaar.Client.", StringComparison.Ordinal)))
        {
            // Hard dependencies of every manifest in the same family: a project without a manifest of its own is part of the module
            // that a sibling project declares (Bazaar.Server.Setup is part of the module declared in Bazaar.Server.Setup.Host).
            var hard = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (key, own) in facts.Where(f => SameFamily(f.Key, source.Project)))
            {
                hard.UnionWith(own.Hard);
            }

            reachableProjects.TryGetValue(source.Project, out var reachable);
            foreach (Match call in RequiredCall().Matches(source.Text))
            {
                var typeName = call.Groups[1].Value.Split('.')[^1];
                if (!declaredIn.TryGetValue(typeName, out var owners)
                    || owners.Any(o => SameFamily(o, source.Project))
                    || !owners.Any(o => IsModuleProject(o, facts, allIds))
                    || (reachable is not null && !owners.Overlaps(reachable))
                    || DeclaredAsNeed(source.Text, typeName)
                    || owners.Any(o => (facts.TryGetValue(o, out var ownerFacts) && ownerFacts.Ids.Overlaps(hard)) || hard.Any(id => IdMatchesProject(id, o))))
                {
                    continue;
                }

                var line = source.Text.AsSpan(0, call.Index).Count('\n') + 1;
                yield return $"{source.Path}:{line} {typeName} (owned by {string.Join(", ", owners.Order(StringComparer.Ordinal))})";
            }
        }
    }

    private static List<Source> LoadSources() =>
        ArchitectureRules.SourceFiles(Directory.EnumerateDirectories(Path.Combine(RepoPaths.Root, "src")))
            .Select(f => new Source(
                ComponentManifestScan.ProjectOf(f.Path.Replace('\\', '/')) ?? string.Empty,
                f.Path.Replace('\\', '/'),
                f.Text))
            .Where(s => s.Project.Length > 0)
            .ToList();

    /// <summary>For each src project, the src projects it references directly or through other projects.</summary>
    private static Dictionary<string, HashSet<string>> Reachable(IEnumerable<string> projects)
    {
        var direct = projects.ToDictionary(
            p => p,
            p => File.Exists(RepoPaths.ProjectFile(p))
                ? ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(p)).ToHashSet(StringComparer.Ordinal)
                : [],
            StringComparer.Ordinal);
        var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var project in direct.Keys)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var stack = new Stack<string>(direct[project]);
            while (stack.Count > 0)
            {
                var next = stack.Pop();
                if (seen.Add(next) && direct.TryGetValue(next, out var more))
                {
                    foreach (var reference in more)
                    {
                        stack.Push(reference);
                    }
                }
            }

            result[project] = seen;
        }

        return result;
    }

    /// <summary>No module resolves another module's service as required unless it declared the dependency or the need.</summary>
    [Fact]
    public void No_module_requires_a_foreign_service_it_did_not_declare()
    {
        var sources = LoadSources();
        var found = Violations(sources, Reachable(sources.Select(s => s.Project).Distinct(StringComparer.Ordinal))).Order(StringComparer.Ordinal).ToArray();

        Assert.True(
            found.Length == 0,
            "GetRequiredService for a service another module owns, without a hard DependsOn or a typeof() need in the same file. "
            + "Degrade instead (docs/design/BAZAAR-COMPONENTS.md section 4.3, Bazaar.Degradation.Abstractions):\n" + string.Join('\n', found));
    }

    /// <summary>The scan flags a seeded violation and accepts the three allowed shapes.</summary>
    [Fact]
    public void Scan_flags_a_seeded_violation_and_accepts_declared_needs()
    {
        var foreign = new Source("Bazaar.Server.Other", "src/Bazaar.Server.Other/IOther.cs", "public interface IOther; new ComponentManifest(Id: \"other\", Version: \"1\", Kind: k, DependsOn: [], Provides: []);");
        var consumer = new Source("Bazaar.Server.Mine", "src/Bazaar.Server.Mine/Mine.cs", "x.GetRequiredService<IOther>();");
        var reach = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
        {
            ["Bazaar.Server.Mine"] = ["Bazaar.Server.Other"],
        };

        Assert.Single(Violations([foreign, consumer], reach));
        Assert.Empty(Violations([foreign, consumer with { Text = "needs: [typeof(IOther)]; x.GetRequiredService<IOther>();" }], reach));
        Assert.Empty(Violations([foreign, consumer with { Project = "Bazaar.Server.Other.Postgres" }], reach));

        var withHard = new Source("Bazaar.Server.Mine", "src/Bazaar.Server.Mine/Component.cs",
            "x.GetRequiredService<IOther>(); new ComponentManifest(Id: \"mine\", Version: \"1\", Kind: k, DependsOn: [\"other\"], Provides: []);");
        var otherManifest = foreign with { Text = "public interface IOther; new ComponentManifest(Id: \"other\", Version: \"1\", Kind: k, DependsOn: [], Provides: []);" };
        Assert.Empty(Violations([otherManifest, withHard], reach));
    }
}
