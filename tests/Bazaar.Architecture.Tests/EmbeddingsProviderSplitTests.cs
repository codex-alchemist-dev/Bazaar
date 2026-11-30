using System.Xml.Linq;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// DECISIONS-LOG round 40 (applies round 39): the neutral Embeddings project holds no provider, each provider is its own module that
/// references the abstractions only, and the host composes the providers it ships. Fake is not composed in production.
/// </summary>
public class EmbeddingsProviderSplitTests
{
    private const string _neutral = "Bazaar.Server.Embeddings";
    private static readonly string[] _providers = ["Bazaar.Server.Embeddings.Remote", "Bazaar.Server.Embeddings.Gateway", "Bazaar.Server.Embeddings.Fake"];

    /// <summary>Project names referenced by a csproj, from its ProjectReference items.</summary>
    private static HashSet<string> ProjectReferences(string project)
    {
        var doc = XDocument.Load(RepoPaths.ProjectFile(project));
        return doc.Descendants("ProjectReference")
            .Select(e => Path.GetFileNameWithoutExtension(e.Attribute("Include")!.Value.Replace('\\', '/').Split('/').Last()))
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The neutral project references no provider module.</summary>
    [Fact]
    public void Neutral_embeddings_project_references_no_provider()
    {
        var refs = ProjectReferences(_neutral);
        Assert.DoesNotContain(_providers, p => refs.Contains(p));
    }

    /// <summary>A provider references only the abstractions, the secret contract and Cdax.</summary>
    [Fact]
    public void Provider_projects_reference_only_abstractions_and_platform()
    {
        var allowed = new HashSet<string>(StringComparer.Ordinal) { "Bazaar.Server.Embeddings.Abstractions", "Bazaar.Secrets.Abstractions", "Bazaar.Resilience.Abstractions", "Bazaar.Server.Modules.Abstractions" };
        foreach (var provider in _providers)
        {
            var bad = ProjectReferences(provider).Where(r => !allowed.Contains(r) && !r.StartsWith("Cdax.", StringComparison.Ordinal)).ToArray();
            Assert.True(bad.Length == 0, $"{provider} references {string.Join(", ", bad)}; a provider references the neutral contracts only.");
        }
    }

    /// <summary>The host composes the production providers and does not reference the Fake module.</summary>
    [Fact]
    public void Host_composes_remote_and_gateway_but_not_fake()
    {
        var refs = ProjectReferences("Bazaar.Server.Host");
        Assert.Contains("Bazaar.Server.Embeddings.Remote", refs);
        Assert.Contains("Bazaar.Server.Embeddings.Gateway", refs);
        Assert.DoesNotContain("Bazaar.Server.Embeddings.Fake", refs);
    }

    /// <summary>Core does not reference any embedding provider.</summary>
    [Fact]
    public void Core_references_no_embedding_provider()
    {
        var refs = ProjectReferences("Bazaar.Server");
        Assert.DoesNotContain(_providers, p => refs.Contains(p));
    }
}
