using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.Vms.Lifecycle;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Vms.WindowsSandbox.Tests;

public sealed class WindowsSandboxNetworkIsolationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly VmStartContext _vm = new(Guid.NewGuid(), Guid.NewGuid(), "ref", VmBackendKeys.WindowsSandbox, VmGuestOs.Windows);

    [Theory]
    [InlineData(WindowsSandboxNetworking.Disable, true)]
    [InlineData(WindowsSandboxNetworking.Default, false)]
    public async Task A_guest_is_isolated_by_construction_only_when_networking_is_disabled(WindowsSandboxNetworking networking, bool expected)
    {
        var isolation = new WindowsSandboxNetworkIsolation(networking);

        Assert.Equal(VmBackendKeys.WindowsSandbox, isolation.BackendKey);
        Assert.Equal(expected, await isolation.IsIsolatedByConstructionAsync(_vm, Ct));
    }

    [Theory]
    [InlineData(null, WindowsSandboxNetworking.Disable)]
    [InlineData("not-a-mode", WindowsSandboxNetworking.Disable)]
    [InlineData("Default", WindowsSandboxNetworking.Default)]
    [InlineData("disable", WindowsSandboxNetworking.Disable)]
    public void The_configured_mode_defaults_to_disabled_when_unset_or_unreadable(string? configured, WindowsSandboxNetworking expected)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(configured is null ? [] : new Dictionary<string, string?> { [WindowsSandboxBackendFactory.SectionName + ":Networking"] = configured })
            .Build();

        Assert.Equal(expected, WindowsSandboxBackendFactory.NetworkingOf(configuration));
    }

    [Fact]
    public async Task The_component_registers_the_isolation_with_the_backend_and_not_without_one()
    {
        var withBackend = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [WindowsSandboxBackendFactory.SectionName + ":HostBaseImage"] = Guid.NewGuid().ToString(),
            [WindowsSandboxBackendFactory.SectionName + ":ConfigDirectory"] = Path.Combine(Path.GetTempPath(), "bazaar-wsb-" + Guid.NewGuid().ToString("N")),
            [WindowsSandboxBackendFactory.SectionName + ":Networking"] = "Default",
        }).Build();
        var services = new ServiceCollection();
        new VmsWindowsSandboxComponent().AddServices(services, withBackend);
        using var provider = services.BuildServiceProvider();

        var isolation = Assert.Single(provider.GetServices<IVmNetworkIsolation>());
        Assert.False(await isolation.IsIsolatedByConstructionAsync(_vm, Ct));

        var empty = new ServiceCollection();
        new VmsWindowsSandboxComponent().AddServices(empty, new ConfigurationBuilder().Build());
        Assert.DoesNotContain(empty, d => d.ServiceType == typeof(IVmNetworkIsolation));
    }
}
