using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.VmMounts.Tests;

public sealed class VmMountsComponentTests
{
    private static ServiceCollection Compose(Dictionary<string, string?> values)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        new VmMountsComponent().AddServices(services, configuration);
        return services;
    }

    [Fact]
    public void With_no_agents_root_the_component_registers_no_manager()
    {
        var services = Compose([]);

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(Abstractions.IMountManager));
    }

    [Fact]
    public void With_a_root_but_no_ports_the_manager_is_absent_and_the_rearm_service_idles()
    {
        var services = Compose(new() { ["VmMounts:AgentsRoot"] = Path.GetTempPath() });
        using var provider = services.BuildServiceProvider();

        Assert.Null(provider.GetService<Abstractions.IMountManager>());
        Assert.NotEmpty(provider.GetServices<IHostedService>());
    }
}
