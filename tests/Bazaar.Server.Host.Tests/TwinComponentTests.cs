using Bazaar.Server.Host.Composition;
using Bazaar.Server.Twin;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests;

public sealed class TwinComponentTests
{
    [Fact]
    public void Host_ships_the_twin_component_with_soft_vault_and_projects_dependencies()
    {
        Assert.Contains(HostComponents.All, c => c.Manifest.Id == "twin");
        Assert.Empty(TwinComponent.ManifestDefinition.DependsOn);
        Assert.Equal(["vault", "projects"], TwinComponent.ManifestDefinition.Soft);

        var order = ComponentGraph.Order(HostComponents.All.Select(c => c.Manifest)).Select(m => m.Id).ToList();
        Assert.Contains("twin", order);
    }

    [Fact]
    public async Task With_a_store_the_component_stores_facts_and_serves_the_pane()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ITwinFactStore, InMemoryTwinFactStore>();
        new TwinComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();
        var ct = TestContext.Current.CancellationToken;

        Assert.IsType<InMemoryTwinFactStore>(provider.GetRequiredService<ITwinFactStore>());
        await provider.GetRequiredService<ITwinFactStore>().UpsertAsync(
            [new TwinFactEntry("alpha", "dependency", "Npgsql", "10", 1, TwinFactState.Active, Bazaar.Server.Twin.Prose.TwinTrust.AgentVerified, "repo-file",
                [new Bazaar.Server.Twin.Prose.TwinSourceRef("repo-file", "Directory.Packages.props", "abc")], null, DateTimeOffset.UnixEpoch)],
            ct);

        var pane = await provider.GetRequiredService<ITwinPane>().BuildAsync(TwinViewer.Owner, ct);

        Assert.Equal(1, pane.Model.GetProperty("projects").GetArrayLength());
    }
}
