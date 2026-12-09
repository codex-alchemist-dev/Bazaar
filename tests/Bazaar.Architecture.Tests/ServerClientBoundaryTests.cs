using System.Xml.Linq;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Server/client boundary: no Bazaar.Server.* project references a Bazaar.Client.* project, and the reverse. The two sides share only
/// *.Abstractions projects and Bazaar.Contracts. The one exception is a named composition root: a program that wires server pieces
/// for a terminal UI that runs on the server box (docs/design/58-server-tui.md, section 2). There is no baseline: every other
/// violation fails at once.
/// </summary>
public class ServerClientBoundaryTests
{
    /// <summary>Composition roots of the server TUI (doc 58): they compose the server's pieces by design, so the boundary does not apply to them.</summary>
    internal static readonly string[] CompositionRoots = ["Bazaar.Client.Tui.Host.Postgres", "Bazaar.Client.Tui.InstallerHost"];

    internal static bool IsServer(string n) => n == "Bazaar.Server" || n.StartsWith("Bazaar.Server.", StringComparison.Ordinal);

    internal static bool IsClient(string n) => n == "Bazaar.Client" || n.StartsWith("Bazaar.Client.", StringComparison.Ordinal);

    internal static bool IsShared(string n) => n == "Bazaar.Contracts" || n.EndsWith(".Abstractions", StringComparison.Ordinal);

    internal static IEnumerable<string> Violations(IEnumerable<(string Project, IEnumerable<string> References)> projects) =>
        projects
            .SelectMany(p => p.References
                .Where(r => !IsShared(r) && !IsShared(p.Project) && !CompositionRoots.Contains(p.Project, StringComparer.Ordinal)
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

    [Fact]
    public void No_server_client_reference()
    {
        var found = Current().ToArray();
        Assert.True(found.Length == 0, "Server and client share only *.Abstractions and Bazaar.Contracts:\n" + string.Join('\n', found));
    }

    [Fact]
    public void Composition_roots_name_existing_projects()
    {
        var missing = CompositionRoots.Where(r => !Directory.Exists(Path.Combine(RepoPaths.Root, "src", r))).ToArray();
        Assert.True(missing.Length == 0, "Composition roots with no src project: " + string.Join(", ", missing));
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
            ("Bazaar.Client.Tui.InstallerHost", ["Bazaar.Server.Setup.Host"]),
        };
        Assert.Equal(["Bazaar.Client.Seeded -> Bazaar.Server.Host", "Bazaar.Server.Seeded -> Bazaar.Client.Core"], Violations(seeded));
    }
}
