using System.Xml.Linq;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// The pane and chat contracts are UI-toolkit-neutral (audit P2 #11, doc 41b sections 2 and 3). A head that is not Avalonia
/// must be able to load a pane module, so these abstractions name no Avalonia package, no Avalonia project and no Avalonia
/// namespace. The Avalonia side lives in Bazaar.Client.Panes.Avalonia and Bazaar.Client.Chat.Avalonia.
/// </summary>
public class UiNeutralPaneContractTests
{
    private static readonly string[] _neutralProjects =
    [
        "Bazaar.Client.Panes.Abstractions",
        "Bazaar.Client.Chat.Abstractions",
    ];

    [Theory]
    [MemberData(nameof(NeutralProjects))]
    public void Contract_references_no_avalonia_package_or_project(string project)
    {
        var csproj = RepoPaths.ProjectFile(project);
        var xml = XDocument.Load(csproj);

        var packages = xml.Descendants("PackageReference").Select(e => e.Attribute("Include")?.Value ?? string.Empty);
        Assert.DoesNotContain(packages, p => p.StartsWith("Avalonia", StringComparison.Ordinal));

        var projects = ArchitectureRules.ProjectReferenceNames(csproj);
        Assert.DoesNotContain(projects, p => p.Contains("Avalonia", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(NeutralProjects))]
    public void Contract_sources_name_no_avalonia_namespace(string project)
    {
        var directory = Path.GetDirectoryName(RepoPaths.ProjectFile(project))!;
        var offenders = Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj"))
            .Where(f => File.ReadAllLines(f).Any(l => l.TrimStart().StartsWith("using Avalonia", StringComparison.Ordinal)))
            .Select(Path.GetFileName);

        Assert.Empty(offenders);
    }

    public static IEnumerable<object[]> NeutralProjects() => _neutralProjects.Select(p => new object[] { p });
}
