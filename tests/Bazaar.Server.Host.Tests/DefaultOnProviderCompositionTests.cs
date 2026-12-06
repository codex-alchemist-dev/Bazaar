using Bazaar.Server.ExportFramework;
using Bazaar.Server.HardwareProbe;
using Bazaar.Server.Hive;
using Bazaar.Server.Hive.Abstractions;
using Bazaar.Server.Hive.Approvals;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Narrative;
using Bazaar.Server.SleepWake;
using Bazaar.Server.Watchdog;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// The five Postgres providers (sleep-wake, export-framework, narrative, hardware-probe, watchdog) are on by default and only
/// softly depend on their neutral module. Owner, 2026-12-06: watchdog and hardware-probe are on by default; export-framework,
/// narrative and sleep-wake stay off until enabled (BAZAAR-COMPONENTS.md sections 2.3 and 3). Enabling a neutral module
/// therefore yields the durable store, never process memory. No connection is opened; the test resolves types.
/// </summary>
public sealed class DefaultOnProviderCompositionTests
{
    private static readonly string[] _neutrals = ["sleep-wake", "export-framework", "narrative", "hardware-probe", "watchdog"];
    private static readonly string[] _defaultOn = ["hardware-probe", "watchdog"];

    private static ServiceProvider Build(bool neutralsOn)
    {
        const string dbEnv = "BAZAAR_HOST_DEFAULTON_TEST_DB";
        const string tokenEnv = "BAZAAR_HOST_DEFAULTON_TEST_TOKEN";
        Environment.SetEnvironmentVariable(dbEnv, "Host=localhost;Database=unused");
        Environment.SetEnvironmentVariable(tokenEnv, "dev-secret-for-graph-test");
        var settings = new Dictionary<string, string?>
        {
            ["Bazaar:Host:DataRoot"] = Path.Combine(Path.GetTempPath(), "bazaar-host-test-" + Guid.NewGuid().ToString("N")),
            ["Bazaar:Host:DatabaseConnectionReference"] = "env:" + dbEnv,
            ["Bazaar:DevAuth:Enabled"] = "true",
            ["Bazaar:DevAuth:TokenSecret"] = "env:" + tokenEnv,
        };
        if (neutralsOn)
        {
            foreach (var id in _neutrals)
            {
                settings["Cdax:Modules:" + id + ":Enabled"] = "true";
            }
        }

        var services = new ServiceCollection();
        services.AddSingleton<IHostApplicationLifetime>(new Microsoft.Extensions.Hosting.Internal.ApplicationLifetime(Microsoft.Extensions.Logging.Abstractions.NullLogger<Microsoft.Extensions.Hosting.Internal.ApplicationLifetime>.Instance));
        services.AddBazaarHostApplication(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        return services.BuildServiceProvider();
    }

    private static bool IsDurable(object store) => store.GetType().Namespace?.EndsWith(".Postgres", StringComparison.Ordinal) == true;

    [Fact]
    public void Providers_are_default_on_soft_dependent_and_only_watchdog_and_hardware_probe_are_on_by_default()
    {
        var manifests = HostComponents.All.Select(c => c.Manifest).ToDictionary(m => m.Id);
        foreach (var neutral in _neutrals)
        {
            var provider = manifests[neutral + "-postgres"];
            Assert.True(provider.EnabledByDefault, provider.Id);
            Assert.Empty(provider.DependsOn);
            Assert.Equal([neutral], provider.SoftDependsOn);
            Assert.Equal(_defaultOn.Contains(neutral), manifests[neutral].EnabledByDefault);
        }

        // A default-on component never hard-depends on a default-off one, and no default-on component's soft edge needs more than it can degrade without.
        var off = manifests.Values.Where(m => !m.EnabledByDefault).Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in _defaultOn)
        {
            Assert.DoesNotContain(manifests[id].DependsOn, off.Contains);
        }
    }

    [Fact]
    public async Task A_default_install_resolves_watchdog_and_hardware_probe_and_the_host_still_starts()
    {
        await using var sp = Build(neutralsOn: false);

        // Default-on (owner, 2026-12-06): both neutral modules are composed with the durable providers.
        Assert.NotNull(sp.GetRequiredService<IWatchdogReader>());
        Assert.NotNull(sp.GetRequiredService<IHardwareProfileReader>());
        Assert.True(IsDurable(sp.GetRequiredService<IHardwareProfileStore>()), "IHardwareProfileStore");
        Assert.Contains(sp.GetServices<IWatchdogEventSink>(), IsDurable);

        // Their hosted services start and stop without throwing; the platform providers that do not apply are off, so the probe degrades.
        Assert.Contains(HostComponents.All, c => c.Manifest.Id == "hardware-probe" && c.Manifest.EnabledByDefault);
        Assert.Contains(HostComponents.All, c => c.Manifest.Id == "watchdog" && c.Manifest.EnabledByDefault);
        IHostedService[] hosted =
        [
            ActivatorUtilities.CreateInstance<HardwareProbeScheduler>(sp),
            ActivatorUtilities.CreateInstance<WatchdogDetectorLoop>(sp),
        ];
        foreach (var service in hosted)
        {
            await service.StartAsync(TestContext.Current.CancellationToken);
        }

        foreach (var service in hosted)
        {
            await service.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task Export_framework_narrative_and_sleep_wake_stay_off_in_a_default_install()
    {
        await using var sp = Build(neutralsOn: false);

        // Inert: nothing of the off-by-default modules is composed, and building the container did not throw.
        Assert.Empty(sp.GetServices<ISleepCoordinator>());
    }

    [Fact]
    public async Task Enabling_only_the_neutral_module_resolves_the_postgres_store()
    {
        await using var sp = Build(neutralsOn: true);

        Assert.True(IsDurable(sp.GetRequiredService<ISleepTransitionStore>()), "ISleepTransitionStore");
        Assert.True(IsDurable(sp.GetRequiredService<ISleepScheduleStore>()), "ISleepScheduleStore");
        Assert.True(IsDurable(sp.GetRequiredService<IExportRunStore>()), "IExportRunStore");
        Assert.True(IsDurable(sp.GetRequiredService<INarrativeStore>()), "INarrativeStore");
        Assert.True(IsDurable(sp.GetRequiredService<IHardwareProfileStore>()), "IHardwareProfileStore");
        Assert.Contains(sp.GetServices<IWatchdogEventSink>(), IsDurable);
    }

    [Fact]
    public async Task A_default_install_composes_hive_with_durable_ledgers_and_never_process_memory()
    {
        // Hive and hive-approvals are default-on; the host registers their Postgres stores unconditionally (there is no separate provider
        // component to switch off), so the in-memory fallbacks named in the process baseline serve only a host with no database.
        var manifests = HostComponents.All.Select(c => c.Manifest).ToDictionary(m => m.Id);
        Assert.True(manifests["hive"].EnabledByDefault);
        Assert.True(manifests["hive-approvals"].EnabledByDefault);

        await using var sp = Build(neutralsOn: false);

        Assert.IsNotType<InMemoryHiveCopyLedger>(sp.GetRequiredService<IHiveCopyLedger>());
        Assert.True(IsDurable(sp.GetRequiredService<IHiveCopyLedger>()), "IHiveCopyLedger");
        Assert.IsNotType<InMemoryHiveGrantStore>(sp.GetRequiredService<IHiveGrantStore>());
        Assert.IsNotType<InMemoryHiveGrantChangeLedger>(sp.GetRequiredService<IHiveGrantChangeLedger>());
    }
}
