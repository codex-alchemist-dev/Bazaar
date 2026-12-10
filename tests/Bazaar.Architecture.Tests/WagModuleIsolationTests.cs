namespace Bazaar.Architecture.Tests;

/// <summary>
/// The Workload Authorization Grant module is optional (doc 97, "Degrades cleanly without it"): no project may depend on it, so removing it
/// changes nothing else. Only the module's own projects (and their tests and test-support projects) reference each other, and the host
/// composition may reference the module to compose it.
/// </summary>
public class WagModuleIsolationTests
{
    private const string _prefix = "Bazaar.Server.CredentialBroker.Wag";
    private const string _host = "Bazaar.Server.Host";
    // The generated contract-snapshot tests reference every *.Abstractions project (doc 49 section 8) to pin its API surface. That is a test-only
    // reference, not a product dependency: deleting the Wag module still changes nothing else.
    private const string _contractsKit = "Bazaar.Abstractions.Contracts.Tests";
    private static readonly string[] _roots = ["src", "tests"];

    /// <summary>True for a module project (<c>Bazaar.Server.CredentialBroker.Wag</c> and its dotted children) or a test project named after one.</summary>
    internal static bool IsWagProject(string name) =>
        name == _prefix || name.StartsWith(_prefix + ".", StringComparison.Ordinal);

    /// <summary>The referencing projects that may not reference a Wag project.</summary>
    internal static IEnumerable<string> Offenders(IEnumerable<(string Project, IEnumerable<string> References)> projects) =>
        projects
            .Where(p => !IsWagProject(p.Project) && p.Project != _host && p.Project != _contractsKit)
            .SelectMany(p => p.References.Where(IsWagProject).Select(r => $"{p.Project} -> {r}"))
            .Order(StringComparer.Ordinal);

    private static IEnumerable<(string Project, IEnumerable<string> References)> Projects() =>
        _roots
            .Select(d => Path.Combine(RepoPaths.Root, d))
            .Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "*.csproj", SearchOption.AllDirectories))
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj"))
            .Select(f => (Path.GetFileNameWithoutExtension(f), ArchitectureRules.ProjectReferenceNames(f).ToArray().AsEnumerable()));

    [Fact]
    public void Only_the_wag_projects_their_tests_and_the_host_reference_the_wag_module()
    {
        var offenders = Offenders(Projects()).ToArray();

        Assert.True(offenders.Length == 0, "No project but the Wag module projects, their tests and Bazaar.Server.Host may reference Bazaar.Server.CredentialBroker.Wag*:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void The_wag_projects_exist_and_the_rule_sees_a_planted_offender()
    {
        Assert.True(File.Exists(RepoPaths.ProjectFile(_prefix)));
        Assert.True(File.Exists(RepoPaths.ProjectFile(_prefix + ".Abstractions")));
        Assert.True(File.Exists(RepoPaths.ProjectFile(_prefix + ".Postgres")));
        Assert.True(File.Exists(RepoPaths.ProjectFile(_prefix + ".Setup")));

        var planted = new (string, IEnumerable<string>)[]
        {
            ("Bazaar.Server.CredentialBroker", [_prefix + ".Abstractions"]),
            (_host, [_prefix]),
            (_prefix + ".Tests", [_prefix]),
            ("Bazaar.Server.CredentialBroker.Rotation", ["Bazaar.Server.CredentialBroker.Abstractions"]),
            ("Bazaar.Server.CredentialBroker.Wager", [_prefix + "r"]),
        };

        Assert.Equal(["Bazaar.Server.CredentialBroker -> Bazaar.Server.CredentialBroker.Wag.Abstractions"], Offenders(planted));
    }

    [Fact]
    public void The_wag_core_does_not_reference_a_database_or_the_wag_postgres_provider()
    {
        foreach (var project in new[] { _prefix, _prefix + ".Abstractions" })
        {
            var refs = ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(project)).ToArray();
            Assert.DoesNotContain(_prefix + ".Postgres", refs);
        }
    }
}
