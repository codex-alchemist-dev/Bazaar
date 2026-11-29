using System.Xml.Linq;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Doc 94 (channel registry, P-08) and doc 02 (C41): the server-side UnifiedPush wake sender is its own module. It depends on the
/// channel-neutral notification contracts only, with no server host, server core, client or push project reference, and no
/// package reference, so it can be loaded without the server host.
/// </summary>
public class ServerWakeChannelSplitTests
{
    private const string _project = "Bazaar.Server.Notifications.UnifiedPush";

    private static readonly string[] _forbiddenReferences =
    [
        "Bazaar.Server",
        "Bazaar.Server.Host",
        "Bazaar.Client.Core",
        "Bazaar.Client.Push",
    ];

    [Fact]
    public void Server_wake_channel_references_no_server_host_or_client_project()
    {
        var references = ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(_project)).ToArray();

        Assert.Empty(references.Intersect(_forbiddenReferences));
    }

    [Fact]
    public void Server_wake_channel_declares_no_package()
    {
        var packages = XDocument.Load(RepoPaths.ProjectFile(_project))
            .Descendants("PackageReference")
            .ToArray();

        Assert.Empty(packages);
    }
}
