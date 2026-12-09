using Bazaar.ModulePermissions;
using Bazaar.Server.ModuleHost;
using Cdax.Core;
using Cdax.Kodo.Modules;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.ModuleHost.Tests;

public sealed class ModuleHealthPollerTests
{
    private static async Task<(ModuleActivationHost Host, ModulePermissionGate Gate)> Started()
    {
        var gate = new ModulePermissionGate(new ModuleActivationHostTests.NullSink(), TimeProvider.System);
        var host = new ModuleActivationHost(
            [new ComponentManifest("weather", "1.0.0", ComponentKind.Feature, [], [])],
            [new TestModuleHealth("weather")],
            new ModuleActivationHostTests.Packages(ModuleActivationHostTests.Package("weather", "gc.post")),
            new ModuleActivationHostTests.Store(ModuleActivationHostTests.Approval("weather", "gc.post")),
            new ModuleActivationHostTests.Signatures(),
            new ModuleActivationHostTests.Owner(),
            gate,
            new ConfigurationBuilder().Build(),
            NullLogger<ModuleActivationHost>.Instance);
        await host.ActivateAllAsync(TestContext.Current.CancellationToken);
        return (host, gate);
    }

    private static ModuleHealthPoller Poller(ModuleActivationHost host, params IModuleHealth[] contracts) =>
        new(contracts, host, new ConfigurationBuilder().Build(), TimeProvider.System, NullLogger<ModuleHealthPoller>.Instance);

    [Fact]
    public async Task A_failing_contract_deactivates_its_module()
    {
        var (host, gate) = await Started();

        var changed = await Poller(host, new TestModuleHealth("weather", HealthStatus.Pass, HealthStatus.Fail)).PollOnceAsync(TestContext.Current.CancellationToken);

        Assert.Equal("weather", Assert.Single(changed).ModuleId);
        Assert.Equal(ModuleAccessDecision.DeniedModuleNotRunning, gate.Check("weather", new ModuleAccess("gc.post")));
    }

    [Fact]
    public async Task A_probe_that_throws_counts_as_failing()
    {
        var (host, _) = await Started();

        var changed = await Poller(host, new TestModuleHealth("weather", HealthStatus.Pass, HealthStatus.Pass, throws: true)).PollOnceAsync(TestContext.Current.CancellationToken);

        Assert.Single(changed);
    }

    [Fact]
    public async Task Healthy_and_unknown_contracts_change_nothing()
    {
        var (host, gate) = await Started();

        var changed = await Poller(
            host,
            new TestModuleHealth("weather", HealthStatus.Pass, HealthStatus.Pass),
            new TestModuleHealth("not-a-component", HealthStatus.Fail, HealthStatus.Fail)).PollOnceAsync(TestContext.Current.CancellationToken);

        Assert.Empty(changed);
        Assert.Equal(ModuleAccessDecision.Allowed, gate.Check("weather", new ModuleAccess("gc.post")));
    }

    [Fact]
    public async Task With_no_contracts_a_poll_does_nothing()
    {
        var (host, _) = await Started();

        Assert.Empty(await Poller(host).PollOnceAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_modules_own_contract_wins_over_its_manifest_derived_one()
    {
        var (host, gate) = await Started();
        var manifest = new ComponentManifest("weather", "1.0.0", ComponentKind.Feature, [], []);

        // The manifest-derived contract is registered first, as a component does, and the module's own contract fails.
        var changed = await Poller(host, new Bazaar.Server.Modules.Health.ManifestModuleHealth(manifest), new TestModuleHealth("weather", ready: HealthStatus.Fail))
            .PollOnceAsync(TestContext.Current.CancellationToken);

        Assert.Equal("weather", Assert.Single(changed).ModuleId);
        Assert.Equal(ModuleAccessDecision.DeniedModuleNotRunning, gate.Check("weather", new ModuleAccess("gc.post")));
    }
}
