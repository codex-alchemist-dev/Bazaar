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

    [Fact]
    public async Task Out_of_the_box_every_decision_is_refused_until_a_real_taint_source_is_registered()
    {
        using var provider = Build([]);

        var verdict = await provider.GetRequiredService<EgressDeciderPipeline>().EvaluateAsync("a", "example.com", 443, null, null, null, TestContext.Current.CancellationToken);

        Assert.False(verdict.Allowed);
        Assert.Equal(EgressDecisionReasons.DeciderFault, verdict.Reason);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(5, true)]
    [InlineData(30, true)]
    [InlineData(31, false)]
    [InlineData(-1, false)]
    public void The_decider_timeout_setting_accepts_one_to_thirty_seconds_and_ships_at_five(int seconds, bool valid)
    {
        Assert.Equal(5, VmEgressSettings.DeciderTimeoutSeconds.Default);
        Assert.Contains(VmEgressSettings.DeciderTimeoutSeconds, VmEgressSettings.All);
        var options = new VmEgressOptions { DeciderTimeout = TimeSpan.FromSeconds(seconds) };

        if (valid)
        {
            options.Validate();
        }
        else
        {
            Assert.Throws<ArgumentOutOfRangeException>(options.Validate);
        }
    }
}
