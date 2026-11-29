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
