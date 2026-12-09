using Bazaar.Server.Enforcement;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Verification.Confined.Tests;

public sealed class RunnerTests
{
    private sealed class FakeLauncher(bool tested, bool network = false) : IConfinedCommandLauncher
    {
        public int Runs { get; private set; }

        public string ProviderKind => "fake";

        public bool Tested => tested;

        public string? UntestedReason => tested ? null : "probe failed";

        public bool NetworkEnabled => network;

        public EnforcementReport GetEnforcementReport(string instanceKind) =>
            ConfinementProbeRules.Evaluate("fake", instanceKind, ConfinementProbeRulesTests.Good(network)).Report;

        public Task<ProcessResult> RunAsync(ConfinedCommand command, CancellationToken ct = default)
        {
            Runs++;
            return Task.FromResult(new ProcessResult(7, false, "out"));
        }
    }

    [Fact]
    public async Task Runs_through_the_launcher_and_returns_its_exit_code()
    {
        var l = new FakeLauncher(true);
        var r = await new ConfinedProcessRunner(l, new ConfinedRunnerOptions()).RunAsync("git", ["status"], "w", TimeSpan.FromSeconds(1), null, TestContext.Current.CancellationToken);
        Assert.Equal(7, r.ExitCode);
        Assert.Equal(1, l.Runs);
    }

    [Fact]
    public async Task An_untested_launcher_never_runs_anything()
    {
        var l = new FakeLauncher(false);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => new ConfinedProcessRunner(l, new ConfinedRunnerOptions()).RunAsync("git", [], "w", TimeSpan.FromSeconds(1), null, TestContext.Current.CancellationToken));
        Assert.Contains("probe failed", ex.Message);
        Assert.Equal(0, l.Runs);
    }

    [Fact]
    public async Task A_caller_environment_is_refused_by_default()
    {
        var l = new FakeLauncher(true);
        var env = new Dictionary<string, string> { ["GIT_CONFIG_VALUE_0"] = "secret" };
        await Assert.ThrowsAsync<InvalidOperationException>(() => new ConfinedProcessRunner(l, new ConfinedRunnerOptions()).RunAsync("git", [], "w", TimeSpan.FromSeconds(1), env, TestContext.Current.CancellationToken));
        Assert.Equal(0, l.Runs);
        var ok = new ConfinedRunnerOptions { AllowCallerEnvironment = true };
        _ = await new ConfinedProcessRunner(l, ok).RunAsync("git", [], "w", TimeSpan.FromSeconds(1), env, TestContext.Current.CancellationToken);
        Assert.Equal(1, l.Runs);
    }

    [Fact]
    public async Task With_a_proxy_the_start_rule_refuses_because_dns_is_only_partial()
    {
        var l = new FakeLauncher(true, network: true);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => new ConfinedProcessRunner(l, new ConfinedRunnerOptions()).RunAsync("git", [], "w", TimeSpan.FromSeconds(1), null, TestContext.Current.CancellationToken));
        Assert.Contains("NoDirectDns", ex.Message);
    }

    [Fact]
    public async Task An_operator_can_refuse_any_restriction_that_is_not_full()
    {
        var o = new ConfinedRunnerOptions();
        o.EnforcementModes[EnforcedRestriction.DiskCap] = EnforcementMode.Refuse;
        await Assert.ThrowsAsync<InvalidOperationException>(() => new ConfinedProcessRunner(new FakeLauncher(true), o).RunAsync("git", [], "w", TimeSpan.FromSeconds(1), null, TestContext.Current.CancellationToken));
    }

    private static ServiceProvider Build(Dictionary<string, string?> config, bool withLauncher)
    {
        var services = new ServiceCollection();
        if (withLauncher)
        {
            services.AddSingleton<IConfinedCommandLauncher>(new FakeLauncher(true));
        }

        new VerificationConfinedComponent().AddServices(services, new ConfigurationBuilder().AddInMemoryCollection(config).Build());
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Component_registers_the_runner_only_with_a_launcher()
    {
        Assert.IsType<ConfinedProcessRunner>(Build([], true).GetService<IProcessRunner>());
        Assert.Null(Build([], false).GetService<IProcessRunner>());
    }

    [Fact]
    public void The_unconfined_opt_out_is_never_overridden()
    {
        Assert.Null(Build(new() { ["Bazaar:Verification:AllowUnconfinedRunner"] = "true" }, true).GetService<IProcessRunner>());
    }
}
