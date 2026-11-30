namespace Bazaar.Architecture.Tests;

/// <summary>
/// Graph retrieval is part of the Constellation feature (doc 19, owner DECIDED: "not a separate module"). Its contracts live in
/// <c>Bazaar.Constellation.Abstractions</c> and its pipeline and CSR snapshot builder in <c>Bazaar.Server.Constellation</c>. The
/// multi-core CPU kernel is a provider part that depends on the Abstractions only, and a future GPU provider follows the same shape.
/// </summary>
public class GraphRetrievalProviderSplitTests
{
    private const string _constellation = "Bazaar.Server.Constellation";
    private const string _abstractions = "Bazaar.Constellation.Abstractions";
    private const string _cpu = "Bazaar.Server.Constellation.GraphRetrieval.Cpu";

    /// <summary>The Constellation project may not reference the CPU provider: the engine is wired in by the composition root.</summary>
    [Fact]
    public void Constellation_references_no_cpu_provider()
    {
        var declared = ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(_constellation)).ToList();

        Assert.DoesNotContain(_cpu, declared);
    }

    /// <summary>The CPU provider depends on the Constellation Abstractions only and never on the Constellation implementation.</summary>
    [Fact]
    public void Cpu_provider_references_abstractions_not_the_constellation_implementation()
    {
        var declared = ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(_cpu)).ToList();

        Assert.Contains(_abstractions, declared);
        Assert.DoesNotContain(_constellation, declared);
    }
}
