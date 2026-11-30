namespace Bazaar.Architecture.Tests;

/// <summary>
/// Every server module project must be loaded by a named host: reachable through ProjectReference from Bazaar.Server.Host,
/// Bazaar.Server.Setup.Host or Bazaar.Admin, or listed in <c>optional-modules.txt</c> with a reason. A module that no host reaches
/// and that is not optional is unloaded: the host never composes it. Existing unloaded modules are listed in
/// <c>unloaded-modules-baseline.txt</c>. A new unloaded module fails, and a listed one that became reachable (or was removed) fails
/// until its line is removed, so the list only shrinks.
/// </summary>
public sealed class ModuleLoadedTests
{
    private const string _baselineFile = "tests/Bazaar.Architecture.Tests/unloaded-modules-baseline.txt";
    private const string _optionalFile = "tests/Bazaar.Architecture.Tests/optional-modules.txt";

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

    /// <summary>Parses optional-modules.txt lines ("Project | reason"). Comment and blank lines are skipped; a line without a reason has an empty reason.</summary>
    internal static IEnumerable<(string Project, string Reason)> ParseOptional(IEnumerable<string> lines) =>
        lines
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l =>
            {
                var bar = l.IndexOf('|');
                return bar < 0 ? (l, string.Empty) : (l[..bar].Trim(), l[(bar + 1)..].Trim());
            });

    /// <summary>Findings for optional entries: each must name a src project that is a server module, is not loaded by a host, and has a reason.</summary>
    internal static IEnumerable<string> OptionalFindings(IEnumerable<(string Project, IEnumerable<string> References)> projects, IEnumerable<(string Project, string Reason)> optional)
    {
        var list = projects.ToList();
        var names = list.Select(p => p.Project).ToHashSet(StringComparer.Ordinal);
        var reachable = Reachable(list, _roots);
        foreach (var (project, reason) in optional)
        {
            if (!names.Contains(project))
            {
                yield return $"{project}: no src project with this name";
            }
            else if (!IsServerModule(project))
            {
                yield return $"{project}: not a server module";
            }
            else if (reachable.Contains(project))
            {
                yield return $"{project}: already loaded by a named host, remove its line";
            }

            if (reason.Length == 0)
            {
                yield return $"{project}: needs a reason after '|'";
            }
        }
    }

    private static IEnumerable<(string Project, IEnumerable<string> References)> SrcProjects() =>
        Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj"))
            .Select(f => (Project: Path.GetFileNameWithoutExtension(f), References: ArchitectureRules.ProjectReferenceNames(f)));

    private static IEnumerable<(string Project, string Reason)> OptionalEntries() =>
        ParseOptional(File.ReadAllLines(Path.Combine(RepoPaths.Root, _optionalFile)));

    private static HashSet<string> Baseline() =>
        File.ReadAllLines(Path.Combine(RepoPaths.Root, _baselineFile))
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<string> CurrentUnloaded() =>
        UnloadedModules(SrcProjects(), OptionalEntries().Select(o => o.Project));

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

    /// <summary>Every optional entry names a real, unloaded server module and states a reason.</summary>
    [Fact]
    public void Optional_modules_name_existing_unloaded_modules_with_reasons()
    {
        var findings = OptionalFindings(SrcProjects(), OptionalEntries()).ToArray();

        Assert.True(
            findings.Length == 0,
            "Fix or remove these lines in tests/Bazaar.Architecture.Tests/optional-modules.txt:\n" + string.Join('\n', findings));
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

        Assert.Empty(OptionalFindings(projects, [("Bazaar.Server.Opt", "seeded reason")]));
        Assert.Equal(
            [
                "Bazaar.Server.Foo: already loaded by a named host, remove its line",
                "Bazaar.Server.Bar: needs a reason after '|'",
                "Bazaar.Server.Missing: no src project with this name",
            ],
            OptionalFindings(projects, [("Bazaar.Server.Foo", "x"), ("Bazaar.Server.Bar", ""), ("Bazaar.Server.Missing", "x")]).ToArray());
        Assert.Equal(["Bazaar.Server.Foo.Abstractions: not a server module"], OptionalFindings(projects, [("Bazaar.Server.Foo.Abstractions", "x")]).ToArray());

        Assert.True(IsServerModule("Bazaar.Server.Bar") && !IsServerModule("Bazaar.Server.Host") && !IsServerModule("Bazaar.Server.Foo.Abstractions") && !IsServerModule("Bazaar.Admin"));
    }
}
