using Bazaar.Server.ExportFramework;
using Bazaar.Server.HardwareProbe;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Narrative;
using Bazaar.Server.SleepWake;
using Bazaar.Server.Watchdog;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// The five Postgres providers (sleep-wake, export-framework, narrative, hardware-probe, watchdog) are on by default and only
/// softly depend on their neutral module, which stays off by default (BAZAAR-COMPONENTS.md sections 2.3 and 3). Enabling just the
/// neutral module therefore yields the durable store, never process memory. No connection is opened; the test resolves types.
/// </summary>
public sealed class DefaultOnProviderCompositionTests
{
    private static readonly string[] _neutrals = ["sleep-wake", "export-framework", "narrative", "hardware-probe", "watchdog"];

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
        services.AddBazaarHostApplication(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        return services.BuildServiceProvider();
    }

    private static bool IsDurable(object store) => store.GetType().Namespace?.EndsWith(".Postgres", StringComparison.Ordinal) == true;

    [Fact]
    public void Providers_are_default_on_soft_dependent_and_the_neutral_modules_stay_off()
    {
        var manifests = HostComponents.All.Select(c => c.Manifest).ToDictionary(m => m.Id);
        foreach (var neutral in _neutrals)
        {
            var provider = manifests[neutral + "-postgres"];
            Assert.True(provider.EnabledByDefault, provider.Id);
            Assert.Empty(provider.DependsOn);
            Assert.Equal([neutral], provider.SoftDependsOn);
            Assert.False(manifests[neutral].EnabledByDefault, neutral);
        }
    }

    [Fact]
    public async Task Host_starts_with_the_providers_on_and_their_neutral_modules_off()
    {
        await using var sp = Build(neutralsOn: false);

        // Inert: nothing of the neutral modules is composed, and building the container did not throw.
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
}
