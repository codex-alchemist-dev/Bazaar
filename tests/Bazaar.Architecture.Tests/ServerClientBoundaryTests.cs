using System.Xml.Linq;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Server/client boundary: no Bazaar.Server.* project references a Bazaar.Client.* project, and the reverse. The two sides share only
/// *.Abstractions projects and Bazaar.Contracts. Existing violations sit in a baseline that only shrinks.
/// </summary>
public class ServerClientBoundaryTests
{
    private const string _baseline = "tests/Bazaar.Architecture.Tests/server-client-boundary-baseline.txt";

    internal static bool IsServer(string n) => n == "Bazaar.Server" || n.StartsWith("Bazaar.Server.", StringComparison.Ordinal);

    internal static bool IsClient(string n) => n == "Bazaar.Client" || n.StartsWith("Bazaar.Client.", StringComparison.Ordinal);

    internal static bool IsShared(string n) => n == "Bazaar.Contracts" || n.EndsWith(".Abstractions", StringComparison.Ordinal);

    internal static IEnumerable<string> Violations(IEnumerable<(string Project, IEnumerable<string> References)> projects) =>
        projects
            .SelectMany(p => p.References
                .Where(r => !IsShared(r) && !IsShared(p.Project)
                    && ((IsServer(p.Project) && IsClient(r)) || (IsClient(p.Project) && IsServer(r))))
                .Select(r => $"{p.Project} -> {r}"))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

    private static IEnumerable<string> Current()
    {
        var projects = Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj"))
            .Select(f => (Project: Path.GetFileNameWithoutExtension(f), References: (IEnumerable<string>)ArchitectureRules.ProjectReferenceNames(f).ToArray()));
        return Violations(projects);
    }

    private static HashSet<string> Baseline() =>
        File.ReadAllLines(Path.Combine(RepoPaths.Root, _baseline))
            .Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToHashSet(StringComparer.Ordinal);

    [Fact]
    public void No_new_server_client_reference()
    {
        var added = Current().Where(v => !Baseline().Contains(v)).ToArray();
        Assert.True(added.Length == 0, "Server and client share only *.Abstractions and Bazaar.Contracts:\n" + string.Join('\n', added));
    }

    [Fact]
    public void Boundary_baseline_has_no_stale_entries()
    {
        var current = Current().ToHashSet(StringComparer.Ordinal);
        var stale = Baseline().Where(b => !current.Contains(b)).ToArray();
        Assert.True(stale.Length == 0, $"Remove these lines from {_baseline}:\n" + string.Join('\n', stale));
    }

    [Fact]
    public void Seeded_references_are_flagged_and_shared_ones_are_not()
    {
        var seeded = new (string, IEnumerable<string>)[]
        {
            ("Bazaar.Server.Seeded", ["Bazaar.Client.Core"]),
            ("Bazaar.Client.Seeded", ["Bazaar.Server.Host"]),
            ("Bazaar.Client.Ok", ["Bazaar.Contracts", "Bazaar.Server.Mail.Abstractions"]),
            ("Bazaar.Server.Ok", ["Bazaar.Client.Foo.Abstractions"]),
        };
        Assert.Equal(["Bazaar.Client.Seeded -> Bazaar.Server.Host", "Bazaar.Server.Seeded -> Bazaar.Client.Core"], Violations(seeded));
    }
}
