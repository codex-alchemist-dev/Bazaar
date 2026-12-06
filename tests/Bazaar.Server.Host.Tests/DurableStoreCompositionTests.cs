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
/// With the Postgres provider components on, the composed host resolves the durable stores and not the process-memory defaults the neutral
/// modules register with TryAdd (docs/design/75 section 5.10, 76 section 5.4, 74 section 6.5). No connection is opened: the data source is
/// built lazily and the test only resolves types.
/// </summary>
public sealed class DurableStoreCompositionTests
{
    private static readonly string[] _providers =
    [
        "sleep-wake", "export-framework", "narrative", "hardware-probe", "watchdog",
        "sleep-wake-postgres", "export-framework-postgres", "narrative-postgres", "hardware-probe-postgres", "watchdog-postgres",
    ];

    private static ServiceProvider Build(bool providersOn)
    {
        const string dbEnv = "BAZAAR_HOST_DURABLE_TEST_DB";
        const string tokenEnv = "BAZAAR_HOST_DURABLE_TEST_TOKEN";
        Environment.SetEnvironmentVariable(dbEnv, "Host=localhost;Database=unused");
        Environment.SetEnvironmentVariable(tokenEnv, "dev-secret-for-graph-test");
        var settings = new Dictionary<string, string?>
        {
            ["Bazaar:Host:DataRoot"] = Path.Combine(Path.GetTempPath(), "bazaar-host-test-" + Guid.NewGuid().ToString("N")),
            ["Bazaar:Host:DatabaseConnectionReference"] = "env:" + dbEnv,
            ["Bazaar:DevAuth:Enabled"] = "true",
            ["Bazaar:DevAuth:TokenSecret"] = "env:" + tokenEnv,
        };
        foreach (var id in _providers)
        {
            settings["Cdax:Modules:" + id + ":Enabled"] = providersOn ? "true" : "false";
        }

        var services = new ServiceCollection();
        services.AddBazaarHostApplication(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        return services.BuildServiceProvider();
    }

    private static bool IsDurable(object store) => store.GetType().Namespace?.EndsWith(".Postgres", StringComparison.Ordinal) == true;

    [Fact]
    public void Provider_components_are_listed_in_the_distribution()
    {
        var ids = HostComponents.All.Select(c => c.Manifest.Id).ToHashSet();
        foreach (var id in _providers)
        {
            Assert.Contains(id, ids);
        }
    }

    [Fact]
    public async Task Enabled_providers_win_over_the_process_memory_defaults()
    {
        await using var sp = Build(providersOn: true);

        Assert.True(IsDurable(sp.GetRequiredService<ISleepTransitionStore>()), "ISleepTransitionStore");
        Assert.True(IsDurable(sp.GetRequiredService<ISleepScheduleStore>()), "ISleepScheduleStore");
        Assert.True(IsDurable(sp.GetRequiredService<IExportRunStore>()), "IExportRunStore");
        Assert.True(IsDurable(sp.GetRequiredService<INarrativeStore>()), "INarrativeStore");
        Assert.True(IsDurable(sp.GetRequiredService<IHardwareProfileStore>()), "IHardwareProfileStore");

        var sinks = sp.GetServices<IWatchdogEventSink>().ToList();
        Assert.Contains(sinks, IsDurable);
        Assert.DoesNotContain(sinks, s => s.GetType().Name.StartsWith("Null", StringComparison.Ordinal));
        Assert.DoesNotContain(sp.GetServices<ISleepWakeEventSink>(), s => s.GetType().Name.StartsWith("Null", StringComparison.Ordinal));
    }
}
