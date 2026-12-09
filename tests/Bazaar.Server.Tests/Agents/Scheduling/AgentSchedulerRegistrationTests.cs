using Bazaar.Server.Agents.LoopGuard;
using Bazaar.Server.Agents.Postgres;
using Bazaar.Server.Agents.Scheduling;
using Bazaar.Server.Agents.Turns;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Bazaar.Server.Tests.Agents.Scheduling;

/// <summary>What <see cref="AgentTurnsComponent"/> registers for the wake loop, off and on.</summary>
public sealed class AgentSchedulerRegistrationTests
{
    private static ServiceCollection Compose(params (string Key, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s => KeyValuePair.Create($"{AgentSchedulerOptions.SectionName}:{s.Key}", (string?)s.Value)))
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        // The Postgres agent services read settings (the default tool grants), as the host's configuration provides them.
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton(NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=bazaar"));
        services.AddBazaarAgentsPostgres();
        services.AddCdaxModules(configuration, [new AgentTurnsComponent()]);
        return services;
    }

    private static bool Registers<T>(ServiceCollection services) => services.Any(d => d.ServiceType == typeof(T));

    private static bool RegistersHostedLoop(ServiceCollection services) =>
        services.Any(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(AgentSchedulerService));

    [Fact]
    public async Task On_by_default_registers_the_loop_but_stays_idle_when_the_host_cannot_run_turns()
    {
        // No model gateway and no loop guard: the default-on path logs why and wakes nothing, instead of failing the host.
        var services = Compose();

        Assert.True(RegistersHostedLoop(services));

        await using var provider = services.BuildServiceProvider();
        Assert.True(provider.GetRequiredService<AgentSchedulerOptions>().Enabled);
        var scheduler = provider.GetRequiredService<IAgentScheduler>();
        Assert.Equal(AgentSchedulerPass.Empty, await scheduler.RunOnceAsync(TestContext.Current.CancellationToken));
        Assert.Contains(provider.GetServices<IHostedService>(), h => h is AgentSchedulerService);
    }

    [Fact]
    public async Task On_by_default_builds_the_inbox_scheduler_when_a_runner_and_guard_exist()
    {
        var services = Compose();
        services.AddSingleton<ITurnRunner>(new FakeTurnRunner());
        services.AddSingleton<ILoopGuard>(new FakeLoopGuard());
        await using var provider = services.BuildServiceProvider();

        Assert.IsType<InboxAgentScheduler>(provider.GetRequiredService<IAgentScheduler>());
    }

    [Fact]
    public async Task The_default_wake_gate_denies_every_wake_when_no_kill_switch_engine_is_registered()
    {
        var services = Compose();
        await using var provider = services.BuildServiceProvider();

        var decision = provider.GetRequiredService<IAgentWakeGate>().Check(Guid.CreateVersion7());

        Assert.False(decision.Allowed);
    }

    [Fact]
    public async Task Switched_off_by_the_operator_registers_only_the_options()
    {
        var services = Compose(("Enabled", "false"));

        Assert.False(Registers<IAgentScheduler>(services));
        Assert.False(Registers<IDueAgentReader>(services));
        Assert.False(RegistersHostedLoop(services));

        await using var provider = services.BuildServiceProvider();
        Assert.False(provider.GetRequiredService<AgentSchedulerOptions>().Enabled);
        Assert.DoesNotContain(provider.GetServices<IHostedService>(), h => h is AgentSchedulerService);
    }

    [Fact]
    public void Disabled_with_other_settings_still_registers_no_scheduler()
    {
        var services = Compose(("Enabled", "false"), ("Route", "claude"));

        Assert.False(Registers<IAgentScheduler>(services));
        Assert.False(Registers<IDueAgentReader>(services));
        Assert.False(RegistersHostedLoop(services));
    }

    [Fact]
    public async Task Enabled_registers_the_reader_the_scheduler_and_the_hosted_loop_with_the_bound_options()
    {
        var services = Compose(
            ("Enabled", "true"),
            ("Route", "claude"),
            ("PollInterval", "00:00:05"),
            ("MaxConcurrentTurns", "2"),
            ("GuardTripBackoff", "00:01:00"),
            ("ToolAllowlist:0", "gc.post"));
        services.AddSingleton<ITurnRunner>(new FakeTurnRunner());
        services.AddSingleton<ILoopGuard>(new FakeLoopGuard());

        Assert.True(RegistersHostedLoop(services));

        await using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<AgentSchedulerOptions>();
        Assert.True(options.Enabled);
        Assert.Equal(TimeSpan.FromSeconds(5), options.PollInterval);
        Assert.Equal(2, options.MaxConcurrentTurns);
        Assert.Equal(TimeSpan.FromMinutes(1), options.GuardTripBackoff);
        Assert.IsType<InboxDueAgentReader>(provider.GetRequiredService<IDueAgentReader>());
        Assert.IsType<InboxAgentScheduler>(provider.GetRequiredService<IAgentScheduler>());
        Assert.Contains(provider.GetServices<IHostedService>(), h => h is AgentSchedulerService);
    }

    [Fact]
    public async Task A_scheduler_registered_first_replaces_the_inbox_scheduler()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([
                KeyValuePair.Create($"{AgentSchedulerOptions.SectionName}:Enabled", (string?)"true"),
                KeyValuePair.Create($"{AgentSchedulerOptions.SectionName}:Route", (string?)"claude"),
            ])
            .Build();
        var other = new OtherScheduler();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IAgentScheduler>(other);
        services.AddCdaxModules(configuration, [new AgentTurnsComponent()]);

        await using var provider = services.BuildServiceProvider();

        Assert.Same(other, provider.GetRequiredService<IAgentScheduler>());
        Assert.Contains(provider.GetServices<IHostedService>(), h => h is AgentSchedulerService);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Enabled_with_a_blank_route_composes_because_each_agent_policy_supplies_the_route(string route)
    {
        var services = Compose(("Enabled", "true"), ("Route", route));
        services.AddSingleton<ITurnRunner>(new FakeTurnRunner());
        services.AddSingleton<ILoopGuard>(new FakeLoopGuard());
        await using var provider = services.BuildServiceProvider();

        Assert.IsType<InboxAgentScheduler>(provider.GetRequiredService<IAgentScheduler>());
    }

    [Fact]
    public void An_out_of_range_limit_fails_at_composition_even_while_disabled()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Compose(("MaxConcurrentTurns", "0")));
    }

    [Fact]
    public async Task Enabled_without_a_turn_runner_fails_with_a_clear_error_when_the_hosted_loop_is_resolved()
    {
        // The component registers the production runner, so take it out to stand for a host that replaced it with nothing.
        var services = Compose(("Enabled", "true"), ("Route", "claude"));
        services.RemoveAll<ITurnRunner>();
        services.AddSingleton<ILoopGuard>(new FakeLoopGuard());
        await using var provider = services.BuildServiceProvider();

        var ex = Assert.Throws<InvalidOperationException>(() => provider.GetServices<IHostedService>().ToList());

        Assert.Contains("no ITurnRunner is registered", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Bazaar:AgentTurns:Scheduler:Enabled", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Enabled_without_a_model_gateway_fails_when_the_hosted_loop_is_resolved()
    {
        // The production runner needs an IModelGateway. Without one the loop cannot run a turn, so the host must not start.
        var services = Compose(("Enabled", "true"), ("Route", "claude"));
        services.AddSingleton<ILoopGuard>(new FakeLoopGuard());
        await using var provider = services.BuildServiceProvider();

        Assert.Throws<InvalidOperationException>(() => provider.GetServices<IHostedService>().ToList());
    }

    [Fact]
    public async Task Enabled_without_a_loop_guard_fails_with_a_clear_error()
    {
        var services = Compose(("Enabled", "true"), ("Route", "claude"));
        services.AddSingleton<ITurnRunner>(new FakeTurnRunner());
        // The component registers its own loop guard facade, so take it out to stand for a host that replaced it with nothing.
        services.RemoveAll<ILoopGuard>();
        await using var provider = services.BuildServiceProvider();

        var ex = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IAgentScheduler>());

        Assert.Contains("no ILoopGuard is registered", ex.Message, StringComparison.Ordinal);
    }

    private sealed class OtherScheduler : IAgentScheduler
    {
        public Task<AgentSchedulerPass> RunOnceAsync(CancellationToken ct) => Task.FromResult(AgentSchedulerPass.Empty);
    }
}
