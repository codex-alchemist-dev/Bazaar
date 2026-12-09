namespace Bazaar.Architecture.Tests;

/// <summary>
/// Feature modules must not reference the server library directly. Each module is its own project on Cdax.Core
/// (docs/design/40, CLAUDE.md "Design docs are law"), and Bazaar.Server is the server kernel that hosts load, not a module dependency.
/// The baseline is empty: no project may reference Bazaar.Server (see <see cref="Only_named_hosts_reference_bazaar_server"/>). A new offender fails until it drops
/// the reference, and a listed project that no longer offends fails until its line is removed, so the list only shrinks.
/// </summary>
public class ModuleServerReferenceTests
{
    private static readonly HashSet<string> _namedHosts = new(StringComparer.Ordinal)
        { "Bazaar.Server", "Bazaar.Server.Host", "Bazaar.Server.Setup.Host", "Bazaar.Admin" };

    private const string _baselineFile = "tests/Bazaar.Architecture.Tests/module-server-reference-baseline.txt";

    /// <summary>Every src project declared in the repo, with its ProjectReference names read from disk.</summary>
    private static IEnumerable<(string Project, IEnumerable<string> References)> SrcProjects() =>
        Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj"))
            .Select(f => (Project: Path.GetFileNameWithoutExtension(f), References: ArchitectureRules.ProjectReferenceNames(f)));

    private static HashSet<string> CurrentOffenders() =>
        ArchitectureRules.ModuleServerReferences(SrcProjects()).ToHashSet(StringComparer.Ordinal);

    private static HashSet<string> Baseline() =>
        File.ReadAllLines(Path.Combine(RepoPaths.Root, _baselineFile))
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>A feature module that references Bazaar.Server is a new violation unless it is already in the baseline.</summary>
    [Fact]
    public void No_new_module_project_references_bazaar_server()
    {
        var baseline = Baseline();
        var added = CurrentOffenders().Where(p => !baseline.Contains(p)).Order(StringComparer.Ordinal).ToArray();

        Assert.True(
            added.Length == 0,
            "Feature module projects must not reference src/Bazaar.Server (depend on Cdax.Core and the module's Abstractions instead). "
            + "Projects found:\n" + string.Join('\n', added));
    }

    /// <summary>
    /// Only the named hosts may link the server library (Bazaar.Server itself, Bazaar.Server.Host, Bazaar.Server.Setup.Host and Bazaar.Admin).
    /// Every other src project must depend on Cdax.Core and the Abstractions of the modules it uses. No baseline: zero is the rule, so a
    /// src project that links Bazaar.Server fails here even when it is not a feature module.
    /// </summary>
    [Fact]
    public void Only_named_hosts_reference_bazaar_server()
    {
        string[] namedHosts = ["Bazaar.Server", "Bazaar.Server.Host", "Bazaar.Server.Setup.Host", "Bazaar.Admin"];
        var offenders = SrcProjects()
            .Where(p => !namedHosts.Contains(p.Project, StringComparer.Ordinal) && p.References.Contains("Bazaar.Server", StringComparer.Ordinal))
            .Select(p => p.Project)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            offenders.Length == 0,
            "Only Bazaar.Server.Host, Bazaar.Server.Setup.Host and Bazaar.Admin may reference src/Bazaar.Server. Projects found:\n"
            + string.Join('\n', offenders));
    }

    /// <summary>
    /// No non-host Bazaar project may reach src/Bazaar.Server through any chain of ProjectReferences, not only a direct one.
    /// Hive, RyuseiFuda and AgentSafety once reached the server kernel through each other's references; this closure check
    /// catches that shape too. Named hosts are the only exemption, and the baseline is zero.
    /// </summary>
    [Fact]
    public void No_non_host_project_reaches_bazaar_server_transitively()
    {
        var graph = AllProjectGraph();
        var offenders = new List<string>();

        foreach (var project in graph.Keys.Where(k => k.StartsWith("Bazaar.", StringComparison.Ordinal) && !_namedHosts.Contains(k)).Order(StringComparer.Ordinal))
        {
            var chain = ReachChain(graph, project, "Bazaar.Server");
            if (chain is not null)
            {
                offenders.Add(project + ": " + string.Join(" -> ", chain));
            }
        }

        Assert.True(
            offenders.Count == 0,
            "No non-host project may reach src/Bazaar.Server through ProjectReferences (direct or transitive). Chains found:\n"
            + string.Join('\n', offenders));
    }

    /// <summary>Every project under src and external, keyed by name, with its declared ProjectReference names.</summary>
    private static Dictionary<string, string[]> AllProjectGraph()
    {
        var graph = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var root in new[] { "src", "external" })
        {
            foreach (var f in Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, root), "*.csproj", SearchOption.AllDirectories)
                         .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj")))
            {
                graph[Path.GetFileNameWithoutExtension(f)] = ArchitectureRules.ProjectReferenceNames(f).ToArray();
            }
        }
        return graph;
    }

    /// <summary>Breadth-first search over ProjectReference names; returns the chain from <paramref name="from"/> to <paramref name="target"/>, or null.</summary>
    private static List<string>? ReachChain(Dictionary<string, string[]> graph, string from, string target)
    {
        var parent = new Dictionary<string, string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        queue.Enqueue(from);
        var seen = new HashSet<string>(StringComparer.Ordinal) { from };
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            // A named host is a composition root: paths through it are its own business, so the search does not expand it.
            if (current != from && _namedHosts.Contains(current)) continue;
            if (!graph.TryGetValue(current, out var next)) continue;
            foreach (var n in next)
            {
                if (!seen.Add(n)) continue;
                parent[n] = current;
                if (n == target)
                {
                    var chain = new List<string> { n };
                    for (var c = current; ; c = parent[c])
                    {
                        chain.Insert(0, c);
                        if (c == from) break;
                    }
                    return chain;
                }
                queue.Enqueue(n);
            }
        }
        return null;
    }

    /// <summary>The baseline must only shrink. A listed project that no longer references Bazaar.Server, or no longer exists, needs its line removed.</summary>
    [Fact]
    public void Module_server_reference_baseline_has_no_stale_entries()
    {
        var current = CurrentOffenders();
        var stale = Baseline().Where(p => !current.Contains(p)).Order(StringComparer.Ordinal).ToArray();

        Assert.True(
            stale.Length == 0,
            "Remove these lines from tests/Bazaar.Architecture.Tests/module-server-reference-baseline.txt (reference removed or project gone):\n"
            + string.Join('\n', stale));
    }

    /// <summary>Every exempt name must be a real src project, so a renamed or deleted project cannot leave a dead exemption behind.</summary>
    [Fact]
    public void Server_reference_exemptions_name_existing_projects()
    {
        var projects = SrcProjects().Select(p => p.Project).ToHashSet(StringComparer.Ordinal);
        var missing = ArchitectureRules.ServerReferenceExemptProjects.Where(p => !projects.Contains(p)).Order(StringComparer.Ordinal).ToArray();

        Assert.True(missing.Length == 0, "Server-reference exemptions with no src project: " + string.Join(", ", missing));
    }
}
