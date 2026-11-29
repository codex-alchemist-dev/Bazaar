namespace Bazaar.Architecture.Tests;

/// <summary>
/// Feature modules must not reference the host executable library (Bazaar.Server.Host). The host composes modules and
/// providers; a module that links it inverts the dependency and lets feature code reach host wiring by name. This rule has
/// no baseline: zero offenders is the rule, so there is nothing to shrink.
/// </summary>
public class HostReferenceTests
{
    private static IEnumerable<(string Project, IEnumerable<string> References)> SrcProjects() =>
        Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj"))
            .Select(f => (Project: Path.GetFileNameWithoutExtension(f), References: ArchitectureRules.ProjectReferenceNames(f)));

    [Fact]
    public void No_feature_module_references_bazaar_server_host()
    {
        var offenders = ArchitectureRules.ModuleHostReferences(SrcProjects()).ToArray();

        Assert.True(
            offenders.Length == 0,
            "Feature module projects must not reference Bazaar.Server.Host (the host composes modules, modules do not link the host). "
            + "Projects found:\n" + string.Join('\n', offenders));
    }

    /// <summary>Seeded self-check: the predicate flags a feature module that links the host, and ignores the host, exempt projects and the bare server.</summary>
    [Fact]
    public void Seeded_host_reference_is_flagged_and_exemptions_are_not()
    {
        var seeded = new (string Project, IEnumerable<string> References)[]
        {
            ("Bazaar.Server.Seeded", ["Bazaar.Server.Host"]),
            ("Bazaar.Server.Host", ["Bazaar.Server.Host"]),
            ("Bazaar.Client.Core", ["Bazaar.Server.Host"]),
            ("Bazaar.Server.Clean", ["Bazaar.Server"]),
        };

        Assert.Equal(["Bazaar.Server.Seeded"], ArchitectureRules.ModuleHostReferences(seeded).ToArray());
    }
}
