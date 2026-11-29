using System.Xml.Linq;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Doc 94 (channel registry, P-03 and P-08) and doc 02 (content-free wake): the server-side FCM wake sender is its own provider
/// module. It references the notifications contracts only, never the server, its host or any client project, and it declares no
/// NuGet package, so the HTTP v1 wire is built from the base class library.
/// </summary>
public class FcmWakeChannelSplitTests
{
    private const string _project = "Bazaar.Server.Notifications.Fcm";

    private static readonly string[] _forbiddenReferences =
    [
        "Bazaar.Server",
        "Bazaar.Server.Host",
        "Bazaar.Client.Core",
        "Bazaar.Client.Push",
    ];

    [Fact]
    public void Fcm_wake_channel_references_no_server_or_client_project()
    {
        var references = ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(_project)).ToArray();

        Assert.Empty(references.Intersect(_forbiddenReferences));
        Assert.Contains("Module.Notifications", references);
    }

    [Fact]
    public void Fcm_wake_channel_declares_no_package()
    {
        var packages = XDocument.Load(RepoPaths.ProjectFile(_project))
            .Descendants("PackageReference")
            .Select(e => e.Attribute("Include")?.Value ?? string.Empty)
            .ToArray();

        Assert.Empty(packages);
    }
}
