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
    public void With_no_probe_module_the_default_probe_is_unavailable_and_health_is_told()
    {
        var parts = new Parts();
        var services = Compose(new() { ["VmMounts:AgentsRoot"] = Path.GetTempPath() });
        services.AddSingleton<Bazaar.Degradation.IDegradedParts>(parts);
        using var provider = services.BuildServiceProvider();

        var probe = provider.GetRequiredService<Abstractions.IHardLinkProbe>();

        Assert.IsType<Containment.UnavailableHardLinkProbe>(probe);
        Assert.Null(probe.GetLinkCount("any"));
        var reported = Assert.Single(parts.Reported);
        Assert.Equal(("vm-mounts", "hard-link-probe"), (reported.Module, reported.Part));
    }

    [Fact]
    public void A_registered_probe_wins_over_the_default()
    {
        var services = new ServiceCollection();
        services.AddSingleton<Abstractions.IHardLinkProbe, FakeHardLinkProbe>();
        new VmMountsComponent().AddServices(
            services, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["VmMounts:AgentsRoot"] = Path.GetTempPath() }).Build());
        using var provider = services.BuildServiceProvider();

        Assert.IsType<FakeHardLinkProbe>(provider.GetRequiredService<Abstractions.IHardLinkProbe>());
    }

    private sealed class Parts : Bazaar.Degradation.IDegradedParts
    {
        public List<Bazaar.Degradation.DegradedPart> Reported { get; } = [];

        public void Report(string moduleId, string part, IReadOnlyList<string> missing) => Reported.Add(new(moduleId, part, missing));

        public IReadOnlyList<Bazaar.Degradation.DegradedPart> Snapshot() => Reported;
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
