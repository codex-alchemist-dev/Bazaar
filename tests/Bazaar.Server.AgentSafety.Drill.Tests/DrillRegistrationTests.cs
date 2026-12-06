using Bazaar.Degradation;
using Bazaar.Server.Security.KillSwitch;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.AgentSafety.Drill.Tests;

public sealed class DrillRegistrationTests
{
    [Fact]
    public async Task The_registration_resolves_the_runner_status_and_scheduler()
    {
        var h = new DrillHarness(new FakeTimeProvider());
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(h.Engine);
        services.AddSingleton<IAgentContainment>(h.Containment);
        services.AddSingleton<IDrillProbe>(h.Containment);
        services.AddSingleton<IDrillTarget>(h.Target);
        services.AddBazaarKillSwitchDrill();

        await using var provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<DrillRunner>());
        Assert.IsType<DrillStatus>(provider.GetRequiredService<IDrillStatus>());
        Assert.IsType<UnavailableDrillResultStore>(provider.GetRequiredService<IDrillResultStore>());
        Assert.Contains(provider.GetServices<IHostedService>(), s => s is DrillScheduler);
    }

    [Fact]
    public void A_store_registered_before_the_drill_is_kept()
    {
        var durable = new InMemoryDrillResultStore();
        var services = new ServiceCollection();
        services.AddSingleton<IDrillResultStore>(durable);
        services.AddBazaarKillSwitchDrill();

        using var provider = services.BuildServiceProvider();

        Assert.Same(durable, provider.GetRequiredService<IDrillResultStore>());
    }

    [Fact]
    public async Task With_no_database_the_store_refuses_reports_the_missing_part_and_the_scheduler_does_not_run_a_drill()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero));
        var h = new DrillHarness(time);
        var parts = new RecordingParts();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IDegradedParts>(parts);
        services.AddSingleton(h.Engine);
        services.AddSingleton<IAgentContainment>(h.Containment);
        services.AddSingleton<IDrillProbe>(h.Containment);
        services.AddSingleton<IDrillTarget>(h.Target);
        services.AddBazaarKillSwitchDrill();
        await using var provider = services.BuildServiceProvider();

        var store = provider.GetRequiredService<IDrillResultStore>();

        Assert.Null(await store.LatestAsync(ct));
        Assert.Null(await provider.GetRequiredService<IDrillStatus>().GetLatestAsync(ct));
        var unavailable = Assert.IsType<UnavailableDrillResultStore>(store);
        await Assert.ThrowsAsync<PartUnavailableException>(() => store.AddAsync(
            new DrillResult(Guid.NewGuid(), time.GetUtcNow(), TimeSpan.Zero, []), ct));
        Assert.Contains(parts.Reported, p => p.Name == unavailable.Part.Name && p.Missing.Count == 1);
        Assert.Equal("agent-safety:drill-results", unavailable.Part.Name);
    }

    private sealed class RecordingParts : IDegradedParts
    {
        public List<DegradedPart> Reported { get; } = [];

        public void Report(string moduleId, string part, IReadOnlyList<string> missing) => Reported.Add(new DegradedPart(moduleId, part, missing));

        public IReadOnlyList<DegradedPart> Snapshot() => Reported;
    }
}
