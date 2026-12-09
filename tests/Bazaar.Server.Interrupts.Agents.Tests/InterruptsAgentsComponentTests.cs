using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Gc.Write;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Interrupts.Agents.Tests;

public sealed class InterruptsAgentsComponentTests
{
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    [Fact]
    public void The_manifest_names_the_module_and_what_it_provides()
    {
        var manifest = new InterruptsAgentsComponent().Manifest;

        Assert.Equal("interrupts-agents", manifest.Id);
        Assert.Equal(["feature:interrupt-turn-gate"], manifest.Provides);
        Assert.False(string.IsNullOrWhiteSpace(manifest.Description));
        Assert.NotEmpty(manifest.Tags ?? []);
    }

    [Fact]
    public async Task The_gate_resolves_even_though_the_resumer_holds_the_gate()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IInterruptStackService, StubStack>();
        services.AddSingleton<IInterruptResumeStore, StubResumeStore>();
        services.AddSingleton<ITurnStore, FakeTurns>();
        // The real runner is the resumer and takes the gate as a constructor argument, as this stand-in does.
        services.AddSingleton<ITurnResumer>(sp => new GateHoldingResumer(sp.GetService<ITurnInterruptGate>()));
        services.AddSingleton<IGcLogWriter, CapturingGcWriter>();
        new InterruptsAgentsComponent().AddServices(services, Config());
        await using var provider = services.BuildServiceProvider(validateScopes: true);

        var resumer = (GateHoldingResumer)provider.GetRequiredService<ITurnResumer>();

        Assert.IsType<InterruptTurnGate>(resumer.Gate);
        Assert.Same(resumer.Gate, provider.GetRequiredService<ITurnInterruptGate>());
        Assert.IsType<InterruptGcAnnouncer>(Assert.Single(provider.GetServices<IInterruptStackObserver>()));
    }

    [Fact]
    public async Task Without_the_store_or_the_runner_there_is_no_gate_and_turns_never_suspend()
    {
        var services = new ServiceCollection();
        new InterruptsAgentsComponent().AddServices(services, Config());
        await using var provider = services.BuildServiceProvider();

        Assert.Null(provider.GetService<ITurnInterruptGate>());
        Assert.Null(provider.GetService<InterruptTurnGate>());
        // No GC writer: the observer does nothing and never throws.
        var observer = Assert.Single(provider.GetServices<IInterruptStackObserver>());
        await observer.OnPoppedAsync(new InterruptFrame(Guid.NewGuid(), Guid.NewGuid(), null, InterruptSource.Owner, "x", Guid.NewGuid(), InterruptFrameState.Done, DateTimeOffset.UnixEpoch, null, 1), null, TestContext.Current.CancellationToken);
    }

    [Fact]
    public void The_sweep_interval_has_a_safe_default_and_ignores_out_of_range_values()
    {
        Assert.Equal(30, InterruptAgentsOptions.From(Config()).ResumeSweepSeconds);
        Assert.Equal(120, InterruptAgentsOptions.From(Config(("Bazaar:Interrupts:ResumeSweepSeconds", "120"))).ResumeSweepSeconds);
        Assert.Equal(30, InterruptAgentsOptions.From(Config(("Bazaar:Interrupts:ResumeSweepSeconds", "1"))).ResumeSweepSeconds);
        Assert.Equal(30, InterruptAgentsOptions.From(Config(("Bazaar:Interrupts:ResumeSweepSeconds", "soon"))).ResumeSweepSeconds);
    }
}
