using System.Xml.Linq;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Doc 29 (Background delivery): each push provider is its own device-side module. The Fcm and UnifiedPush modules depend on the
/// provider abstractions only, with no SDK package and no client, server or head project, so the Android head supplies the Firebase
/// and UnifiedPush seams. The abstractions project stays free of both.
/// </summary>
public class PushProviderSplitTests
{
    private static readonly string[] _forbiddenReferences =
    [
        "Bazaar.Client.Push",
        "Bazaar.Client.Core",
        "Bazaar.Client.Mobile",
        "Bazaar.Server",
        "Bazaar.Server.Host",
    ];

    [Theory]
    [InlineData("Bazaar.Client.Push.Fcm")]
    [InlineData("Bazaar.Client.Push.UnifiedPush")]
    public void Push_provider_module_references_only_the_abstractions(string project)
    {
        var references = ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(project)).ToArray();

        Assert.All(references, r => Assert.Equal("Bazaar.Client.Push.Abstractions", r));
        Assert.Empty(references.Intersect(_forbiddenReferences));
    }

    [Theory]
    [InlineData("Bazaar.Client.Push.Fcm")]
    [InlineData("Bazaar.Client.Push.UnifiedPush")]
    public void Push_provider_module_declares_no_package(string project)
    {
        var packages = XDocument.Load(RepoPaths.ProjectFile(project))
            .Descendants("PackageReference")
            .Select(e => e.Attribute("Include")?.Value ?? string.Empty)
            .ToArray();

        Assert.Empty(packages);
    }

    [Fact]
    public void Push_provider_abstractions_has_no_project_or_package_reference()
    {
        var project = RepoPaths.ProjectFile("Bazaar.Client.Push.Abstractions");

        Assert.Empty(ArchitectureRules.ProjectReferenceNames(project));
        Assert.Empty(XDocument.Load(project).Descendants("PackageReference"));
    }
}
