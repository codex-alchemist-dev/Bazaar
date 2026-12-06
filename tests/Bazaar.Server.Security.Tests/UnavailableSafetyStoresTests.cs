using System.Security.Cryptography;
using Bazaar.Degradation;
using Bazaar.Server.PsychWard.Abstractions;
using Bazaar.Server.Security.Budgets;
using Bazaar.Server.Security.KillSwitch;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Security.Tests;

/// <summary>The stand-ins for a host with no database fail closed (owner, 2026-12-06).</summary>
public sealed class UnavailableSafetyStoresTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DegradedPart _part = new("agent-safety", "x", ["a database"]);

    [Fact]
    public async Task The_nonce_store_records_nothing_and_accepts_nothing()
    {
        var store = new UnavailableNonceStore(_part);
        var nonce = RandomNumberGenerator.GetBytes(16);

        await Assert.ThrowsAsync<PartUnavailableException>(() =>
            store.AddAsync(new PendingNonce(nonce, "agent", "device", DateTimeOffset.UtcNow.AddMinutes(1)), Ct));

        // Whatever was presented, no nonce was ever recorded, so none is consumable and a replay cannot succeed.
        Assert.Null(await store.TryConsumeAsync(nonce, Ct));
        Assert.Null(await store.TryConsumeAsync(nonce, Ct));
    }

    [Fact]
    public async Task The_token_budget_store_denies_consumption_and_keeps_nothing()
    {
        var store = new UnavailableTokenBudgetStore(_part);

        var decision = await store.TryConsume("agent", DateTimeOffset.UtcNow, 1, new TokenBudgetOptions(), Ct);
        var zero = await store.TryConsume("agent", DateTimeOffset.UtcNow, 0, new TokenBudgetOptions(), Ct);

        Assert.False(decision.Allowed);
        Assert.False(zero.Allowed);
        Assert.Equal(0, decision.Remaining);
        Assert.True(decision.RetryAfter > TimeSpan.Zero);
        await Assert.ThrowsAsync<PartUnavailableException>(() => store.Append("agent", DateTimeOffset.UtcNow, 1, Ct));
        await Assert.ThrowsAsync<PartUnavailableException>(() => store.LoadSince("agent", DateTimeOffset.MinValue, Ct));
    }

    [Fact]
    public async Task The_budget_service_over_the_stand_in_denies_and_does_not_call_the_ward()
    {
        var ward = new CountingWard();
        using var service = new TokenBudgetService(new TokenBudgetOptions(), new UnavailableTokenBudgetStore(_part), TimeProvider.System, ward);

        var decision = await service.TryConsume(Guid.NewGuid().ToString(), 10, Ct);

        Assert.False(decision.Allowed);
        Assert.Equal(0, ward.Reports);
    }

    [Fact]
    public async Task The_kill_switch_state_store_cannot_be_loaded_or_changed()
    {
        var store = new UnavailableKillSwitchStateStore(_part);
        var stop = new KillSwitchStop(KillSwitchScope.Global, null, "owner", "r", DateTimeOffset.UtcNow);

        await Assert.ThrowsAsync<PartUnavailableException>(() => store.LoadAsync(Ct));
        await Assert.ThrowsAsync<PartUnavailableException>(() => store.SetGlobalAsync(stop, Ct));
        await Assert.ThrowsAsync<PartUnavailableException>(() => store.ClearGlobalAsync(Ct));
        await Assert.ThrowsAsync<PartUnavailableException>(() => store.SetAgentStopAsync(stop with { AgentId = "a" }, Ct));
        await Assert.ThrowsAsync<PartUnavailableException>(() => store.ClearAgentStopAsync("a", Ct));
    }

    [Fact]
    public async Task The_engine_over_the_kill_switch_stand_in_denies_every_effect_and_reports_failing_health()
    {
        var engine = new KillSwitchEngine(new InMemoryKillSwitchAuditSink(), new Containment(), new UnavailableKillSwitchStateStore(_part));

        await Assert.ThrowsAsync<PartUnavailableException>(() => engine.WaitUntilStateLoadedAsync(Ct));

        Assert.False(engine.Evaluate("agent", ToolEffect.Read).Allowed);
        Assert.False(engine.Evaluate("agent", ToolEffect.Egress).Allowed);
        Assert.True(await engine.IsFrozenAsync("agent", Ct));
        Assert.Equal(Bazaar.Server.Modules.Health.ModuleHealthStatus.Failing, engine.CheckStateHealth().Status);
    }

    [Fact]
    public async Task The_containment_state_store_never_reads_as_free()
    {
        var store = new UnavailableContainmentStateStore(_part);

        await Assert.ThrowsAsync<PartUnavailableException>(() => store.LoadAsync(Ct));
        await Assert.ThrowsAsync<PartUnavailableException>(() => store.AddAsync(new ContainedAgent("a", DateTimeOffset.UtcNow, "o"), Ct));
        await Assert.ThrowsAsync<PartUnavailableException>(() => store.RemoveAsync("a", Ct));
    }

    [Fact]
    public void The_neutral_defaults_are_the_stand_ins_and_none_of_them_is_in_memory()
    {
        var services = new ServiceCollection();
        services.AddAgentSafety(new ConfigurationBuilder().Build());
        var types = services.Where(d => d.ServiceType == typeof(IKillSwitchStateStore) || d.ServiceType == typeof(IContainmentStateStore)
            || d.ServiceType == typeof(INonceStore) || d.ServiceType == typeof(ITokenBudgetStore)).ToList();
        Assert.Equal(4, types.Count);
        using var provider = services.BuildServiceProvider();

        Assert.IsType<UnavailableKillSwitchStateStore>(provider.GetRequiredService<IKillSwitchStateStore>());
        Assert.IsType<UnavailableContainmentStateStore>(provider.GetRequiredService<IContainmentStateStore>());
        Assert.IsType<UnavailableNonceStore>(provider.GetRequiredService<INonceStore>());
        Assert.IsType<UnavailableTokenBudgetStore>(provider.GetRequiredService<ITokenBudgetStore>());
    }

    [Fact]
    public void The_postgres_registration_without_a_data_source_resolves_the_stand_ins_without_throwing()
    {
        var services = new ServiceCollection();
        services.AddBazaarSafetyStatePostgres();
        using var provider = services.BuildServiceProvider();

        Assert.IsType<UnavailableKillSwitchStateStore>(provider.GetRequiredService<IKillSwitchStateStore>());
        Assert.IsType<UnavailableContainmentStateStore>(provider.GetRequiredService<IContainmentStateStore>());
        Assert.IsType<UnavailableTokenBudgetStore>(provider.GetRequiredService<ITokenBudgetStore>());
    }

    private sealed class Containment : IAgentContainment
    {
        public Task ContainAsync(string agentId, string actorId, CancellationToken ct = default) => Task.CompletedTask;

        public Task<ReleaseChallenge?> IssueReleaseChallengeAsync(string agentId, string deviceId, CancellationToken ct = default) =>
            Task.FromResult<ReleaseChallenge?>(null);

        public Task<ContainmentReleaseResult> ReleaseAsync(string agentId, ContainmentReleaseRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ContainmentReleaseResult(ContainmentReleaseOutcome.Denied));
    }

    private sealed class CountingWard : IWardTriggerIntake
    {
        public int Reports { get; private set; }

        public Task<WardOutcome?> ReportOutcomesAsync(Guid agentId, string tag, IReadOnlyList<bool> recent, CancellationToken ct) => throw new NotSupportedException();

        public Task<WardOutcome> ReportCanaryUseAsync(Guid agentId, string detail, CancellationToken ct) => throw new NotSupportedException();

        public Task<WardOutcome?> ReportDeniedCallsAsync(Guid agentId, int deniedCount, string detail, CancellationToken ct) => throw new NotSupportedException();

        public Task<WardOutcome> ReportTokenHardStopAsync(Guid agentId, string limitName, CancellationToken ct)
        {
            Reports++;
            return Task.FromResult(WardOutcome.Refuse("x", null));
        }

        public Task<WardOutcome> SelfReferAsync(Guid agentId, string reason, CancellationToken ct) => throw new NotSupportedException();

        public Task<WardOutcome> OwnerReferAsync(Guid agentId, string reason, CancellationToken ct) => throw new NotSupportedException();
    }
}
