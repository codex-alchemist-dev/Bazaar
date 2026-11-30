namespace Bazaar.Architecture.Tests;

/// <summary>
/// Every server module project must be loaded by a named host: reachable through ProjectReference from Bazaar.Server.Host,
/// Bazaar.Server.Setup.Host or Bazaar.Admin, or optional: its component manifest sets <c>EnabledByDefault: false</c> (shipped, but
/// switched off until the operator enables it). A module that no host reaches and that is not optional is unloaded: the host never
/// composes it. Existing unloaded modules are listed in <c>unloaded-modules-baseline.txt</c>. A new unloaded module fails, and a listed
/// one that became reachable (or was removed) fails until its line is removed, so the list only shrinks.
/// </summary>
public sealed class ModuleLoadedTests
{
    private const string _baselineFile = "tests/Bazaar.Architecture.Tests/unloaded-modules-baseline.txt";

    /// <summary>The named hosts whose ProjectReference closures count as loaded.</summary>
    private static readonly string[] _roots = ["Bazaar.Server.Host", "Bazaar.Server.Setup.Host", "Bazaar.Admin"];

    /// <summary>A server module: a src project named Bazaar.Server.*, not an Abstractions project, and not a named host.</summary>
    internal static bool IsServerModule(string project) =>
        project.StartsWith("Bazaar.Server.", StringComparison.Ordinal)
        && !project.EndsWith(".Abstractions", StringComparison.Ordinal)
        && !SectionFGuardTests.NamedHostProjects.Contains(project, StringComparer.Ordinal);

    /// <summary>Every project reachable through ProjectReference from the roots, the roots included.</summary>
    internal static HashSet<string> Reachable(IEnumerable<(string Project, IEnumerable<string> References)> projects, IEnumerable<string> roots)
    {
        var references = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var (project, refs) in projects)
        {
            references[project] = refs.ToArray();
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>(roots);
        while (queue.Count > 0)
        {
            var name = queue.Dequeue();
            if (!seen.Add(name) || !references.TryGetValue(name, out var next))
            {
                continue;
            }

            foreach (var reference in next)
            {
                queue.Enqueue(reference);
            }
        }

        return seen;
    }

    /// <summary>Server modules that no named host reaches and that are not listed as optional, in name order.</summary>
    internal static IEnumerable<string> UnloadedModules(IEnumerable<(string Project, IEnumerable<string> References)> projects, IEnumerable<string> optional)
    {
        var list = projects.ToList();
        var reachable = Reachable(list, _roots);
        var exempt = optional.ToHashSet(StringComparer.Ordinal);
        return list
            .Select(p => p.Project)
            .Where(IsServerModule)
            .Where(p => !reachable.Contains(p) && !exempt.Contains(p))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
    }

    private static IEnumerable<(string Project, IEnumerable<string> References)> SrcProjects() =>
        Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj"))
            .Select(f => (Project: Path.GetFileNameWithoutExtension(f), References: ArchitectureRules.ProjectReferenceNames(f)));

    /// <summary>Src projects whose component manifest is optional (<c>EnabledByDefault: false</c>).</summary>
    private static HashSet<string> OptionalProjects() =>
        ComponentManifestScan.OptionalProjects(
            ArchitectureRules.SourceFiles(Directory.EnumerateDirectories(Path.Combine(RepoPaths.Root, "src"))
                .Where(d => !Path.GetFileName(d).EndsWith(".Tests", StringComparison.Ordinal))));

    private static HashSet<string> Baseline() =>
        File.ReadAllLines(Path.Combine(RepoPaths.Root, _baselineFile))
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<string> CurrentUnloaded() => UnloadedModules(SrcProjects(), OptionalProjects());

    /// <summary>A server module that no host loads is a new violation unless it is already in the baseline or listed as optional.</summary>
    [Fact]
    public void No_new_unloaded_server_module()
    {
        var baseline = Baseline();
        var added = CurrentUnloaded().Where(p => !baseline.Contains(p)).ToArray();

        Assert.True(
            added.Length == 0,
            "Every server module must be loaded by a named host (Bazaar.Server.Host, Bazaar.Server.Setup.Host or Bazaar.Admin reaches it "
            + "through ProjectReference), or listed in tests/Bazaar.Architecture.Tests/optional-modules.txt with a reason. Unloaded modules:\n"
            + string.Join('\n', added));
    }

    /// <summary>The baseline must only shrink. A listed module that a host now reaches, or that was removed, needs its line removed.</summary>
    [Fact]
    public void Unloaded_modules_baseline_has_no_stale_entries()
    {
        var current = CurrentUnloaded().ToHashSet(StringComparer.Ordinal);
        var stale = Baseline().Where(p => !current.Contains(p)).Order(StringComparer.Ordinal).ToArray();

        Assert.True(
            stale.Length == 0,
            "Remove these lines from tests/Bazaar.Architecture.Tests/unloaded-modules-baseline.txt (a host now loads them, or they are gone):\n"
            + string.Join('\n', stale));
    }

    /// <summary>A project whose manifest is optional (EnabledByDefault false) is exempt, so it is never in the unloaded baseline.</summary>
    [Fact]
    public void Optional_manifest_projects_are_not_in_unloaded_baseline()
    {
        var baseline = Baseline();
        var listed = OptionalProjects().Where(baseline.Contains).Order(StringComparer.Ordinal).ToArray();

        Assert.True(
            listed.Length == 0,
            "These projects declare an optional manifest (EnabledByDefault: false), so remove their lines from "
            + "tests/Bazaar.Architecture.Tests/unloaded-modules-baseline.txt (and lower its count):\n" + string.Join('\n', listed));
    }

    /// <summary>Seeded self-check: a module reached through a chain of references is loaded, an unreferenced one is not, and an optional one is exempt.</summary>
    [Fact]
    public void Seeded_closure_flags_unloaded_modules_and_honours_optional()
    {
        var projects = new (string Project, IEnumerable<string> References)[]
        {
            ("Bazaar.Server.Host", ["Bazaar.Server.Foo"]),
            ("Bazaar.Server.Foo", ["Bazaar.Server.Deep", "Bazaar.Server.Foo.Abstractions"]),
            ("Bazaar.Server.Deep", []),
            ("Bazaar.Server.Foo.Abstractions", []),
            ("Bazaar.Server.Bar", []),
            ("Bazaar.Server.Opt", []),
            ("Bazaar.Server.Lost", ["Bazaar.Server.Foo"]),
        };

        Assert.Equal(["Bazaar.Server.Bar", "Bazaar.Server.Lost", "Bazaar.Server.Opt"], UnloadedModules(projects, []).ToArray());
        Assert.Equal(["Bazaar.Server.Bar", "Bazaar.Server.Lost"], UnloadedModules(projects, ["Bazaar.Server.Opt"]).ToArray());
        Assert.True(IsServerModule("Bazaar.Server.Bar") && !IsServerModule("Bazaar.Server.Host") && !IsServerModule("Bazaar.Server.Foo.Abstractions") && !IsServerModule("Bazaar.Admin"));
    }

    /// <summary>Seeded self-check: a manifest with EnabledByDefault false marks its project optional; a default-on or manifest-less project does not.</summary>
    [Fact]
    public void Seeded_manifest_marks_optional_projects()
    {
        const string optional = """
            public static ComponentManifest ManifestDefinition { get; } = new(
                Id: "seeded-opt",
                Version: "0.1.0",
                Kind: ComponentKind.Feature,
                DependsOn: [],
                Provides: ["feature:seeded-opt"],
                EnabledByDefault: false);
            """;
        const string enabled = """
            public static ComponentManifest ManifestDefinition { get; } = new(
                Id: "seeded-on",
                Version: "0.1.0",
                Kind: ComponentKind.Feature,
                DependsOn: [],
                Provides: ["feature:seeded-on"]);
            """;

        Assert.True(ComponentManifestScan.DeclaresOptional(optional));
        Assert.False(ComponentManifestScan.DeclaresOptional(enabled));
        Assert.False(ComponentManifestScan.DeclaresOptional("public sealed class Plain { }"));

        var sources = new (string Path, string Text)[]
        {
            ("src/Bazaar.Server.SeededOpt/SeededOptComponent.cs", optional),
            ("src/Bazaar.Server.SeededOn/SeededOnComponent.cs", enabled),
        };
        Assert.Equal(["Bazaar.Server.SeededOpt"], ComponentManifestScan.OptionalProjects(sources).ToArray());

        // An optional seeded project with no host reference is exempt from the unloaded rule.
        var projects = new (string Project, IEnumerable<string> References)[]
        {
            ("Bazaar.Server.Host", []),
            ("Bazaar.Server.SeededOpt", []),
            ("Bazaar.Server.SeededOn", []),
        };
        Assert.Equal(["Bazaar.Server.SeededOn"], UnloadedModules(projects, ComponentManifestScan.OptionalProjects(sources)).ToArray());
    }
}
