using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmEgress.Tests;

public sealed class VmEgressComponentTests
{
    private static ServiceProvider Build(Dictionary<string, string?> values)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        new VmEgressComponent().AddServices(services, configuration);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void The_proxy_address_and_port_come_from_the_egress_section()
    {
        using var provider = Build(new()
        {
            [$"{VmEgressComponent.ConfigurationSection}:ProxyAddress"] = "10.0.0.1",
            [$"{VmEgressComponent.ConfigurationSection}:ProxyPort"] = "3128",
        });

        var options = provider.GetRequiredService<VmEgressOptions>();

        Assert.Equal("10.0.0.1", options.ProxyAddress);
        Assert.Equal(3128, options.ProxyPort);
    }

    [Fact]
    public void With_no_section_there_is_no_proxy_address_and_the_enforcer_is_the_unavailable_default()
    {
        using var provider = Build([]);

        Assert.Null(provider.GetRequiredService<VmEgressOptions>().ProxyAddress);
        Assert.IsType<UnavailableEgressEnforcer>(provider.GetRequiredService<IEgressEnforcer>());
    }
}
