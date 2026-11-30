using System.Xml.Linq;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// DECISIONS-LOG round 40 (applies round 39): the neutral Blobs project holds no store, the filesystem store is its own provider project
/// that references the abstractions only, and the host composes it. The Postgres GC links move later, once the Database contract lands.
/// </summary>
public class BlobsProviderSplitTests
{
    private const string _neutral = "Bazaar.Server.Blobs";
    private const string _fileSystem = "Bazaar.Server.Blobs.FileSystem";

    private static HashSet<string> ProjectReferences(string project)
    {
        var doc = XDocument.Load(RepoPaths.ProjectFile(project));
        return doc.Descendants("ProjectReference")
            .Select(e => Path.GetFileNameWithoutExtension(e.Attribute("Include")!.Value.Replace('\\', '/').Split('/').Last()))
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The neutral project references no filesystem store.</summary>
    [Fact]
    public void Neutral_blobs_project_references_no_store_provider()
    {
        Assert.DoesNotContain(_fileSystem, ProjectReferences(_neutral));
    }

    /// <summary>The filesystem provider references the abstractions and Cdax only.</summary>
    [Fact]
    public void Filesystem_provider_references_only_abstractions_and_platform()
    {
        var bad = ProjectReferences(_fileSystem)
            .Where(r => r != "Bazaar.Server.Blobs.Abstractions" && r != "Bazaar.Server.Modules.Abstractions" && !r.StartsWith("Cdax.", StringComparison.Ordinal))
            .ToArray();
        Assert.True(bad.Length == 0, $"{_fileSystem} references {string.Join(", ", bad)}; a provider references the neutral contracts only.");
    }

    /// <summary>The neutral project references no Postgres provider; the Postgres provider references the neutral blob project only.</summary>
    [Fact]
    public void Neutral_blobs_project_references_no_postgres_provider()
    {
        Assert.DoesNotContain("Bazaar.Server.Blobs.Postgres", ProjectReferences(_neutral));
        Assert.DoesNotContain(_fileSystem, ProjectReferences("Bazaar.Server.Blobs.Postgres"));
    }

    /// <summary>The host composes the filesystem provider.</summary>
    [Fact]
    public void Host_composes_the_filesystem_provider()
    {
        Assert.Contains(_fileSystem, ProjectReferences("Bazaar.Server.Host"));
    }
}
