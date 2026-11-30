using Bazaar.Distribution;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Module facts live in the manifest (owner's module principle, 2026-11-30), so two things must agree with the code:
/// <list type="number">
/// <item>A project that looks up another module's service through <c>GetRequiredService</c> or its siblings names that module's component
/// among its manifest's <c>DependsOn</c> or <c>SoftDependsOn</c>. A soft dependency is the default: the module degrades without the other
/// one. There is no baseline; a lookup the manifest does not declare fails the build.</item>
/// <item>Every program holds its list of shipped modules in a distribution manifest (<c>distribution.json</c>, read by
/// <c>Bazaar.Distribution</c>), not in C#. Each entry names a real type in its assembly, the program references that assembly, and every
/// component or pane module the program's project closure ships is listed. The components and pane modules that are shipped but not yet
/// listed are in <c>distribution-coverage-baseline.txt</c>, which only shrinks.</item>
/// </list>
/// </summary>
public sealed class ModuleFactsTests
{
    private const string _baselineFile = "tests/Bazaar.Architecture.Tests/distribution-coverage-baseline.txt";

    /// <summary>The program each distribution manifest belongs to: its project (the closure root) and the manifest's path.</summary>
    private static readonly (string Project, string Path)[] _programs =
    [
        ("Bazaar.Server.Host", "src/Bazaar.Server.Host/Composition/distribution.json"),
        ("Bazaar.Client.Windows", "src/Bazaar.Client.Windows/distribution.json"),
        ("Bazaar.Client.Linux", "src/Bazaar.Client.Linux/distribution.json"),
        ("Bazaar.Client.Android", "src/Bazaar.Client.Android/distribution.json"),
    ];

    private static IEnumerable<(string Path, string Text)> ProductionSources() =>
        ArchitectureRules.SourceFiles(
            Directory.EnumerateDirectories(Path.Combine(RepoPaths.Root, "src"))
                .Where(d => !Path.GetFileName(d).EndsWith(".Tests", StringComparison.Ordinal)))
        .Where(s => !SingleOwnerSeamTests.IsTestPath(s.Path));

    private static List<(string Project, string[] References)> SrcProjects() =>
        Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj"))
            .Select(f => (Project: Path.GetFileNameWithoutExtension(f), References: ArchitectureRules.ProjectReferenceNames(f).ToArray()))
            .ToList();

    private static DistributionManifest Read(string path) =>
        DistributionManifest.Parse(File.ReadAllText(Path.Combine(RepoPaths.Root, path)));

    private static HashSet<string> Baseline() =>
        File.ReadAllLines(Path.Combine(RepoPaths.Root, _baselineFile))
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>A project that looks up another module's service must declare that module's component as a dependency.</summary>
    [Fact]
    public void Every_cross_module_service_lookup_names_its_owner_in_the_manifest()
    {
        // The server host is the composition root: its own glue resolves services of every module it ships, so its lookups are not one
        // module's dependencies. The components that sit in the host project move out to their modules (baseline-zero host work).
        var sources = ProductionSources().Where(s => ComponentManifestScan.ProjectOf(s.Path) != "Bazaar.Server.Host");
        var undeclared = ModuleFactsScan.UndeclaredDependencies(sources).Order(StringComparer.Ordinal).ToArray();

        Assert.True(
            undeclared.Length == 0,
            "A module that resolves another module's service (GetRequiredService, GetService and siblings) must name that module's component "
            + "in its manifest, as SoftDependsOn: [\"id\"] when it degrades without it, or DependsOn when it cannot start without it. "
            + "Soft edges never reorder or block start. Undeclared:\n" + string.Join('\n', undeclared));
    }

    /// <summary>Seeded self-check: an undeclared lookup is flagged, and a declared, self-owned, same-project or ambiguous one is not.</summary>
    [Fact]
    public void Seeded_dependency_scan_flags_only_the_undeclared_lookup()
    {
        (string, string)[] Files(string consumerManifest, string consumerCode) =>
        [
            ("src/Bazaar.Server.Foo/FooComponent.cs", "namespace Bazaar.Server.Foo;\npublic sealed class FooComponent { public static ComponentManifest ManifestDefinition { get; } = new(\n" + consumerManifest + ");\n}\n" + consumerCode),
            ("src/Bazaar.Server.Bar.Abstractions/IBar.cs", "namespace Bazaar.Server.Bar;\npublic interface IBar { }\n"),
            ("src/Bazaar.Server.Bar/BarComponent.cs", "namespace Bazaar.Server.Bar;\npublic sealed class BarComponent { public static ComponentManifest ManifestDefinition { get; } = new(\n    Id: \"bar\", Version: \"0.1.0\", Kind: ComponentKind.Feature, DependsOn: [], Provides: []);\n}\n"),
        ];

        const string lookup = "public static class U { static void M(IServiceProvider sp) => sp.GetRequiredService<IBar>(); }";
        const string own = "Id: \"foo\", Version: \"0.1.0\", Kind: ComponentKind.Feature, DependsOn: [], ";

        Assert.Single(ModuleFactsScan.UndeclaredDependencies(Files(own + "Provides: []", lookup)));
        Assert.Empty(ModuleFactsScan.UndeclaredDependencies(Files(own + "SoftDependsOn: [\"bar\"], Provides: []", lookup)));
        Assert.Empty(ModuleFactsScan.UndeclaredDependencies(Files("Id: \"foo\", Version: \"0.1.0\", Kind: ComponentKind.Feature, DependsOn: [\"bar\"], Provides: []", lookup)));
        Assert.Empty(ModuleFactsScan.UndeclaredDependencies(Files(own + "Provides: []", "public static class U { static void M(IServiceProvider sp) => sp.GetService<IFoo>(); }")));
    }

    /// <summary>Every distribution manifest parses, and every entry names a class that exists in its assembly's project.</summary>
    [Fact]
    public void Every_distribution_entry_names_a_real_type_in_its_assembly()
    {
        var known = ModuleFactsScan.ClassFiles(ProductionSources()).Select(c => (c.Type, c.Project)).ToHashSet();
        var missing = _programs
            .SelectMany(p => Read(p.Path).Entries.Select(e => (p.Project, Entry: e)))
            .Where(x => !known.Contains((x.Entry.Type, x.Entry.Assembly)))
            .Select(x => $"{x.Project}: {x.Entry.Type} in {x.Entry.Assembly}")
            .ToArray();

        Assert.True(missing.Length == 0, "A distribution entry must name a public or internal class declared in the project of its assembly:\n" + string.Join('\n', missing));
    }

    /// <summary>The program project reaches every assembly its distribution manifest lists, and embeds the manifest.</summary>
    [Fact]
    public void Every_program_references_what_its_manifest_lists_and_embeds_the_manifest()
    {
        var projects = SrcProjects();
        var problems = new List<string>();
        foreach (var (project, path) in _programs)
        {
            var reachable = ModuleLoadedTests.Reachable(projects.Select(p => (p.Project, (IEnumerable<string>)p.References)), [project]);
            problems.AddRange(Read(path).Entries
                .Select(e => e.Assembly)
                .Distinct(StringComparer.Ordinal)
                .Where(a => !reachable.Contains(a))
                .Select(a => $"{project} does not reference {a}, which its distribution manifest lists"));

            var csproj = File.ReadAllText(RepoPaths.ProjectFile(project));
            if (!csproj.Contains("distribution.json", StringComparison.Ordinal) || !csproj.Contains("<EmbeddedResource", StringComparison.Ordinal))
            {
                problems.Add($"{project} does not embed distribution.json");
            }

            if (!ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(project)).Contains("Bazaar.Distribution", StringComparer.Ordinal))
            {
                problems.Add($"{project} does not reference Bazaar.Distribution");
            }
        }

        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    /// <summary>The coverage problems: server components and client pane modules that ship but no distribution manifest lists.</summary>
    private static IEnumerable<string> CoverageGaps()
    {
        var sources = ProductionSources().ToList();
        var projects = SrcProjects();
        var graph = projects.Select(p => (p.Project, (IEnumerable<string>)p.References)).ToList();
        var classes = ModuleFactsScan.ClassFiles(sources).ToList();

        var server = Read(_programs[0].Path).Entries.Select(e => e.Type).ToHashSet(StringComparer.Ordinal);
        var shipped = ModuleLoadedTests.Reachable(graph, [_programs[0].Project]);
        foreach (var (type, project) in ModuleFactsScan.ComponentTypes(sources).Distinct().Where(c => shipped.Contains(c.Project) && !server.Contains(c.Type)))
        {
            yield return $"server: {type}";
        }

        // A pane module is covered when a manifest lists it, or lists a holder (a static class with a Modules list) whose source names it.
        var listed = _programs.Skip(1).SelectMany(p => Read(p.Path).Entries).Select(e => e.Type).ToHashSet(StringComparer.Ordinal);
        var holderText = classes.Where(c => listed.Contains(c.Type)).Select(c => c.Text).Distinct().ToList();
        foreach (var (type, _) in ModuleFactsScan.PaneModuleTypes(sources).Distinct())
        {
            var simple = type[(type.LastIndexOf('.') + 1)..];
            if (!listed.Contains(type) && !holderText.Any(t => t.Contains(simple, StringComparison.Ordinal)))
            {
                yield return $"client: {type}";
            }
        }
    }

    /// <summary>A shipped component or pane module that no distribution manifest lists is a new gap unless it is in the baseline.</summary>
    [Fact]
    public void No_new_shipped_module_outside_a_distribution_manifest()
    {
        var baseline = Baseline();
        var added = CoverageGaps().Where(g => !baseline.Contains(g)).Order(StringComparer.Ordinal).ToArray();

        Assert.True(
            added.Length == 0,
            "A component the server host's project closure ships, or a pane module in src, must be listed in a distribution manifest "
            + "(src/Bazaar.Server.Host/Composition/distribution.json or a client head's distribution.json). Not listed:\n" + string.Join('\n', added));
    }

    /// <summary>The baseline only shrinks. A listed gap that is now covered, or gone, needs its line removed.</summary>
    [Fact]
    public void Distribution_coverage_baseline_has_no_stale_entries()
    {
        var current = CoverageGaps().ToHashSet(StringComparer.Ordinal);
        var stale = Baseline().Where(b => !current.Contains(b)).Order(StringComparer.Ordinal).ToArray();

        Assert.True(
            stale.Length == 0,
            "Remove these lines from tests/Bazaar.Architecture.Tests/distribution-coverage-baseline.txt (they are listed in a distribution "
            + "manifest now, or the type is gone), and lower its count in baseline-counts.txt:\n" + string.Join('\n', stale));
    }
}
