namespace Bazaar.Architecture.Tests;

/// <summary>
/// The neutral gateway (src/Bazaar.Server.Gateway) must not compile in provider wire adapters. Each provider module
/// (Anthropic, Gemini) sits beside it, depends only on the gateway's Abstractions, and is wired in by the Host.
/// </summary>
public class GatewayProviderSplitTests
{
    private const string _gateway = "Bazaar.Server.Gateway";
    private const string _gatewayAbstractions = "Bazaar.Server.Gateway.Abstractions";
    private const string _providerPrefix = "Bazaar.Server.Providers.";
    private const string _catalogue = "Bazaar.Server.Gateway.Catalogue";
    private const string _catalogueAbstractions = "Bazaar.Server.Gateway.Catalogue.Abstractions";
    private const string _cataloguePostgres = "Bazaar.Server.Gateway.Catalogue.Postgres";

    /// <summary>
    /// Provider modules that were split out of the neutral gateway. The FreeLLMAPI provider and the Claude lane composition
    /// also sit beside it and depend on the Abstractions only, never on the gateway assembly.
    /// </summary>
    public static readonly TheoryData<string> SplitProviders =
        [
            "Bazaar.Server.Providers.Anthropic",
            "Bazaar.Server.Providers.Gemini",
            "Bazaar.Server.Providers.OpenAi",
            "Bazaar.Server.Providers.FreeLlmApi",
            "Bazaar.Server.Providers.ClaudeLane",
        ];

    /// <summary>The neutral gateway may not reference any provider module: provider code is wired in by the Host, not by the gateway.</summary>
    [Fact]
    public void Gateway_references_no_provider_module()
    {
        var declared = ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(_gateway));

        Assert.DoesNotContain(declared, n => n.StartsWith(_providerPrefix, StringComparison.Ordinal));
    }

    /// <summary>The neutral catalogue depends on the gateway Abstractions only: its vendor list readers come from the provider modules.</summary>
    [Fact]
    public void Neutral_catalogue_references_no_gateway_implementation()
    {
        var declared = ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(_catalogue)).ToList();

        Assert.DoesNotContain(_gateway, declared);
        Assert.Contains(_gatewayAbstractions, declared);
    }

    /// <summary>Among the catalogue projects, only the Postgres store references the gateway implementation.</summary>
    [Fact]
    public void Only_the_catalogue_postgres_store_references_the_gateway_implementation()
    {
        var catalogueProjects = new[] { _catalogue, _catalogueAbstractions, _cataloguePostgres };

        var referencing = catalogueProjects
            .Where(p => ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(p)).Contains(_gateway))
            .ToList();

        Assert.Equal([_cataloguePostgres], referencing);
    }

    /// <summary>A split provider depends on the gateway Abstractions and never on the gateway assembly itself.</summary>
    [Theory]
    [MemberData(nameof(SplitProviders))]
    public void Split_provider_references_gateway_abstractions_not_gateway(string project)
    {
        var declared = ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(project)).ToList();

        Assert.Contains(_gatewayAbstractions, declared);
        Assert.DoesNotContain(_gateway, declared);
    }
}
