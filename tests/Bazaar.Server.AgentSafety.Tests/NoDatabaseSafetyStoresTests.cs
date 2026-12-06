using Bazaar.Degradation;
using Bazaar.Server.Agents.Scheduling;
using Bazaar.Server.AgentSafety.Containment;
using Bazaar.Server.Security.Budgets;
using Bazaar.Server.Security.KillSwitch;
using Bazaar.Server.Security.Quarantine;
using Bazaar.Server.Vms.Lifecycle;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.AgentSafety.Tests;

/// <summary>
/// The composed module on a host with no database (owner, 2026-12-06): the nonce, kill switch, containment and token budget stores are
/// the Unavailable stand-ins and every one of them fails closed. Nothing is kept in process memory.
/// </summary>
public sealed class NoDatabaseSafetyStoresTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string _agent = "6b1f5c1e-3a54-4a0e-93a5-6d1b0a8f0002";

    private sealed class Calls
    {
        public List<string> Log { get; } = [];
    }

    private sealed class Pauser(Calls calls) : IVmPauser
    {
        public Task PauseAsync(string agentId, CancellationToken ct = default)
        {
            calls.Log.Add("pause");
            return Task.CompletedTask;
        }

        public Task ResumeAsync(string agentId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Revoker(Calls calls) : IAgentTokenRevoker
    {
        public Task RevokeAsync(string agentId, CancellationToken ct = default)
        {
            calls.Log.Add("revoke");
            return Task.CompletedTask;
        }

        public Task<TokenResumeResult> ResumeAsync(string agentId, CancellationToken ct = default) =>
            Task.FromResult(new TokenResumeResult(TokenResumeOutcome.NotReversible, "n/a"));
    }

    private sealed class Health : IDegradedParts
    {
        private readonly List<DegradedPart> _parts = [];

        public void Report(string moduleId, string part, IReadOnlyList<string> missing) => _parts.Add(new DegradedPart(moduleId, part, missing));

        public IReadOnlyList<DegradedPart> Snapshot() => _parts;
    }

    private static ServiceProvider Compose(Calls calls, Health health)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IDegradedParts>(health);
        services.AddSingleton<IVmPauser>(new Pauser(calls));
        services.AddSingleton<IAgentTokenRevoker>(new Revoker(calls));
        // No NpgsqlDataSource and no store of any kind.
        services.AddBazaarAgentSafetyModule(new ConfigurationBuilder().Build());
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Every_store_resolves_to_its_unavailable_stand_in_and_health_names_the_missing_database()
    {
        var health = new Health();
        await using var provider = Compose(new Calls(), health);

        Assert.IsType<UnavailableKillSwitchStateStore>(provider.GetRequiredService<IKillSwitchStateStore>());
        Assert.IsType<UnavailableContainmentStateStore>(provider.GetRequiredService<IContainmentStateStore>());
        Assert.IsType<UnavailableTokenBudgetStore>(provider.GetRequiredService<ITokenBudgetStore>());
        Assert.IsType<UnavailableNonceStore>(provider.GetRequiredService<INonceStore>());

        var names = health.Snapshot().Select(p => p.Name).ToArray();
        Assert.Contains("agent-safety:kill-switch-state", names);
        Assert.Contains("agent-safety:containment-state", names);
        Assert.Contains("agent-safety:token-budget", names);
        Assert.Contains("agent-safety:nonce-store", names);
        Assert.All(health.Snapshot().Where(p => p.Part is "kill-switch-state" or "containment-state" or "token-budget" or "nonce-store"),
            p => Assert.Contains("NpgsqlDataSource", p.Reason));
    }

    [Fact]
    public async Task The_kill_switch_reads_as_engaged_when_its_state_cannot_be_loaded_and_never_lifts()
    {
        await using var provider = Compose(new Calls(), new Health());
        var engine = provider.GetRequiredService<KillSwitchEngine>();

        await Assert.ThrowsAsync<PartUnavailableException>(() => engine.WaitUntilStateLoadedAsync(Ct));
        Assert.False(engine.Evaluate(_agent, ToolEffect.Read).Allowed);
        Assert.False(engine.Evaluate(_agent, ToolEffect.Write).Allowed);
        Assert.True(await engine.IsFrozenAsync(_agent, Ct));
        Assert.False(provider.GetRequiredService<IAgentWakeGate>().Check(Guid.Parse(_agent)).Allowed);
        Assert.Equal(Bazaar.Server.Modules.Health.ModuleHealthStatus.Failing, engine.CheckStateHealth().Status);

        // Nothing can be engaged or resumed either: the stop state is not silently changed.
        await Assert.ThrowsAsync<PartUnavailableException>(() => engine.EngageGlobalAsync("owner", "test", Ct));
        Assert.False(engine.Evaluate(_agent, ToolEffect.Write).Allowed);
    }

    [Fact]
    public async Task Containment_still_pauses_and_revokes_reads_never_report_free_and_no_release_is_possible()
    {
        var calls = new Calls();
        await using var provider = Compose(calls, new Health());
        var containment = provider.GetRequiredService<IAgentContainment>();

        Assert.IsType<UnavailableAgentContainment>(containment);
        await Assert.ThrowsAnyAsync<Exception>(() => containment.ContainAsync(_agent, "owner", Ct));
        Assert.Equal(["revoke", "pause"], calls.Log);

        // The check that keeps a contained agent's VM down throws rather than answering "not contained".
        var check = provider.GetRequiredService<IAgentContainmentCheck>();
        await Assert.ThrowsAsync<PartUnavailableException>(() => check.IsContainedAsync(Guid.Parse(_agent), Ct));
        Assert.Null(await containment.IssueReleaseChallengeAsync(_agent, "device-1", Ct));
    }

    [Fact]
    public async Task Budget_consumption_is_denied_without_a_ward_report_for_an_unreadable_store()
    {
        await using var provider = Compose(new Calls(), new Health());
        var budgets = provider.GetRequiredService<ITokenBudgetService>();

        var decision = await budgets.TryConsume(_agent, 1, Ct);

        Assert.False(decision.Allowed);
        Assert.Equal(0, decision.Remaining);
    }
}
