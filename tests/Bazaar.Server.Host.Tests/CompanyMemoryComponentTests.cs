using Bazaar.Server.CompanyMemory;
using Bazaar.Server.Host.Composition;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests;

public sealed class CompanyMemoryComponentTests
{
    [Fact]
    public void Host_ships_the_company_memory_component_with_a_soft_vault_dependency()
    {
        Assert.Contains(HostComponents.All, c => c.Manifest.Id == "company-memory");
        Assert.Empty(CompanyMemoryComponent.ManifestDefinition.DependsOn);
        Assert.Equal(["vault", "constellation", "git", "identity"], CompanyMemoryComponent.ManifestDefinition.Soft);

        var order = ComponentGraph.Order(HostComponents.All.Select(c => c.Manifest)).Select(m => m.Id).ToList();
        Assert.Contains("company-memory", order);
    }

    [Fact]
    public async Task Without_a_vault_nothing_is_held_in_process_memory_and_a_write_refuses()
    {
        var services = new ServiceCollection();
        new CompanyMemoryComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        Assert.IsType<UnconfiguredCompanyDecisionStore>(provider.GetRequiredService<ICompanyDecisionStore>());
        Assert.IsType<UnconfiguredKnowledgePageStore>(provider.GetRequiredService<IKnowledgePageStore>());
        Assert.IsType<UnconfiguredDecisionLinkIndex>(provider.GetRequiredService<IDecisionLinkIndex>());
        var memory = provider.GetRequiredService<ICompanyMemory>();

        await Assert.ThrowsAsync<CompanyMemoryUnavailableException>(() =>
            memory.RecordDecisionAsync(new(Guid.NewGuid(), "a", "A", "Body.", "agent-ana"), TestContext.Current.CancellationToken));
        Assert.Null(await memory.GetChainAsync("0001", TestContext.Current.CancellationToken));
    }
}
