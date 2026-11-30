using System.Text.RegularExpressions;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// A host that composes a feature must also compose that feature's durable store, so it never silently runs on the in-memory default
/// (docs/design/04, "Database, Postgres and SQL modules"). For every <c>src/&lt;Feature&gt;.Postgres</c> project whose <c>&lt;Feature&gt;</c>
/// project a host references directly, the host must reference the Postgres project and call one of its <c>Add*</c> extensions or list
/// its assembly in the host's <c>Composition/distribution.json</c>.
/// Existing gaps sit in a baseline that only shrinks.
/// </summary>
public sealed partial class HostDurableStoreTests
{
    private const string _baselineFile = "tests/Bazaar.Architecture.Tests/host-durable-store-baseline.txt";

    private static readonly string[] _hosts = ["Bazaar.Server.Host", "Bazaar.Client.Tui.Host", "Bazaar.Server.Setup.Host", "Bazaar.Admin"];

    [GeneratedRegex(@"static\s+IServiceCollection\s+(?<name>Add\w+)\s*\(")]
    private static partial Regex ExtensionMethod();

    private static string[] ExtensionNames(string postgresProject)
    {
        var dir = RepoPaths.SourceDirectory(postgresProject);
        return [.. Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj"))
            .SelectMany(f => ExtensionMethod().Matches(File.ReadAllText(f)).Select(m => m.Groups["name"].Value))
            .Distinct(StringComparer.Ordinal)];
    }

    // A host composes a provider module as data when its distribution.json lists the provider's assembly (HostComponents loads it).
    private static HashSet<string> DistributionAssemblies(string host)
    {
        var file = Path.Combine(RepoPaths.SourceDirectory(host), "Composition", "distribution.json");
        return File.Exists(file)
            ? [.. Regex.Matches(File.ReadAllText(file), "\"assembly\"\\s*:\\s*\"(?<a>[^\"]+)\"").Select(m => m.Groups["a"].Value)]
            : [];
    }

    private static HashSet<string> Gaps()
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        var postgresProjects = Directory.EnumerateDirectories(Path.Combine(RepoPaths.Root, "src"), "*.Postgres")
            .Select(d => Path.GetFileName(d))
            .Where(n => File.Exists(RepoPaths.ProjectFile(n)) && File.Exists(RepoPaths.ProjectFile(n[..^".Postgres".Length])))
            .ToArray();

        foreach (var host in _hosts)
        {
            var references = ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(host)).ToHashSet(StringComparer.Ordinal);
            var sources = ArchitectureRules.SourceFiles([RepoPaths.SourceDirectory(host)]).Select(f => f.Text).ToArray();
            foreach (var postgres in postgresProjects)
            {
                var feature = postgres[..^".Postgres".Length];
                if (!references.Contains(feature))
                {
                    continue;
                }

                var called = references.Contains(postgres)
                    && (ExtensionNames(postgres).Any(name => sources.Any(t => t.Contains(name + "(", StringComparison.Ordinal)))
                        || DistributionAssemblies(host).Contains(postgres));
                if (!called)
                {
                    found.Add($"{host} -> {feature}");
                }
            }
        }

        return found;
    }

    private static HashSet<string> Baseline() =>
        File.ReadAllLines(Path.Combine(RepoPaths.Root, _baselineFile))
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);

    [Fact]
    public void A_host_that_composes_a_feature_composes_its_durable_store()
    {
        var added = Gaps().Where(g => !Baseline().Contains(g)).Order(StringComparer.Ordinal).ToArray();
        Assert.True(
            added.Length == 0,
            "A host references a feature but not its .Postgres project, or never calls its Add* extension, so it would run on the in-memory default:\n"
            + string.Join('\n', added));
    }

    [Fact]
    public void Durable_store_baseline_has_no_stale_entries()
    {
        var gaps = Gaps();
        var stale = Baseline().Where(b => !gaps.Contains(b)).Order(StringComparer.Ordinal).ToArray();
        Assert.True(stale.Length == 0, $"Remove these lines from {_baselineFile} (gap closed or project gone):\n" + string.Join('\n', stale));
    }

    [Fact]
    public void Extension_names_are_read_from_a_postgres_project()
    {
        Assert.Contains("AddApprovalsPostgres", ExtensionNames("Bazaar.Approvals.Postgres"));
    }
}
