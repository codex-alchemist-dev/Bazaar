namespace Bazaar.Architecture.Tests;

/// <summary>
/// The neutral graph retrieval project (src/Bazaar.Server.GraphRetrieval) holds the pipeline and the CSR snapshot builder.
/// The multi-core CPU kernel is its own provider project that depends on the Abstractions only, and a future GPU provider
/// follows the same shape. The neutral project never names an engine.
/// </summary>
public class GraphRetrievalProviderSplitTests
{
    private const string _neutral = "Bazaar.Server.GraphRetrieval";
    private const string _abstractions = "Bazaar.Server.GraphRetrieval.Abstractions";
    private const string _cpu = "Bazaar.Server.GraphRetrieval.Cpu";

    /// <summary>The neutral project may not reference the CPU provider: the engine is wired in by the composition root.</summary>
    [Fact]
    public void Neutral_graph_retrieval_references_no_cpu_provider()
    {
        var declared = ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(_neutral)).ToList();

        Assert.DoesNotContain(_cpu, declared);
    }

    /// <summary>The CPU provider depends on the Abstractions only and never on the neutral project.</summary>
    [Fact]
    public void Cpu_provider_references_abstractions_not_neutral_project()
    {
        var declared = ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(_cpu)).ToList();

        Assert.Contains(_abstractions, declared);
        Assert.DoesNotContain(_neutral, declared);
    }
}
