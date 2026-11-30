using Bazaar.Server.Host.Composition;
using Bazaar.Server.Observatory;
using Bazaar.Server.Observatory.Postgres;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Host.Tests;

public sealed class ObservatoryCompositionTests
{
    [Fact]
    public void Host_composition_resolves_the_observatory_service()
    {
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        using var dataSource = NpgsqlDataSource.Create("Host=localhost;Database=unused");
        services.AddSingleton(dataSource);
        new ObservatoryComponent().AddServices(services, configuration);
        new ObservatoryPostgresComponent().AddServices(services, configuration);
        new ObservatoryBridgeComponent().AddServices(services, configuration);
        using var provider = services.BuildServiceProvider(validateScopes: true);

        Assert.NotNull(provider.GetRequiredService<IObservatoryService>());
    }

    [Fact]
    public void Host_ships_the_observatory_modules_in_the_component_graph()
    {
        var ids = HostComponents.All.Select(c => c.Manifest.Id).ToArray();

        Assert.Contains("observatory", ids);
        Assert.NotNull(ComponentGraph.Order(HostComponents.All.Select(c => c.Manifest)));
    }
}
