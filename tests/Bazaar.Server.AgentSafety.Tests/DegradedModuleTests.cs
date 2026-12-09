using Bazaar.Degradation;
using Bazaar.Server.Agents.Scheduling;
using Bazaar.Server.AgentSafety.AutoContainment;
using Bazaar.Server.AgentSafety.Containment;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.Budgets;
using Bazaar.Server.Security.KillSwitch;
using Bazaar.Server.Security.Quarantine;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.AgentSafety.Tests;

/// <summary>
/// _agent safety with its optional owners missing (audit, identity, approvals): every part that gates, contains or releases fails
/// closed, and the background parts idle. Nothing here may allow what the full module would deny.
/// </summary>
public sealed class DegradedModuleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string _agent = "6b1f5c1e-3a54-4a0e-93a5-6d1b0a8f0001";

    private sealed class Calls
    {
        public List<string> Log { get; } = [];
    }

    private sealed class RecordingPauser(Calls calls) : IVmPauser
    {
        public Task PauseAsync(string agentId, CancellationToken ct = default)
        {
            calls.Log.Add("pause");
            return Task.CompletedTask;
        }

        public Task ResumeAsync(string agentId, CancellationToken ct = default)
        {
            calls.Log.Add("vm-resume");
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingRevoker(Calls calls) : IAgentTokenRevoker
    {
        public Task RevokeAsync(string agentId, CancellationToken ct = default)
        {
            calls.Log.Add("revoke");
            return Task.CompletedTask;
        }

        public Task<TokenResumeResult> ResumeAsync(string agentId, CancellationToken ct = default) =>
            Task.FromResult(new TokenResumeResult(TokenResumeOutcome.NotReversible, "n/a"));
    }

    private static ServiceProvider Compose(Calls calls, bool withRevoker = true)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IKillSwitchStateStore, InMemoryKillSwitchStateStore>();
        services.AddSingleton<IContainmentStateStore, InMemoryContainmentStateStore>();
        services.AddSingleton<INonceStore, InMemoryNonceStore>();
        services.AddSingleton<ITokenBudgetStore, InMemoryTokenBudgetStore>();
        services.AddSingleton<IVmPauser>(new RecordingPauser(calls));
        if (withRevoker)
        {
            services.AddSingleton<IAgentTokenRevoker>(new RecordingRevoker(calls));
        }

        // No IAuditLog, no IOwnerKeyRegistry, and (unless a revoker is given) no ICredentialLeaseStore.
        services.AddBazaarAgentSafetyModule(new ConfigurationBuilder().Build());
        return services.BuildServiceProvider();
    }

    private static ContainmentReleaseRequest ForgedRelease() =>
        new(_agent, "device-1", new byte[32], DateTimeOffset.UtcNow.AddMinutes(1), new byte[64]);

    [Fact]
    public async Task Without_audit_and_owner_keys_contain_throws_after_doing_what_it_can_and_release_is_denied()
    {
        var calls = new Calls();
        await using var provider = Compose(calls);
        var containment = provider.GetRequiredService<IAgentContainment>();

        Assert.IsType<UnavailableAgentContainment>(containment);
        await Assert.ThrowsAsync<PartUnavailableException>(() => containment.ContainAsync(_agent, "owner", Ct));
        Assert.Equal(["revoke", "pause"], calls.Log);
        Assert.Contains(await provider.GetRequiredService<IContainmentStateStore>().LoadAsync(Ct), c => c.AgentId == _agent);

        Assert.Null(await containment.IssueReleaseChallengeAsync(_agent, "device-1", Ct));
        Assert.Equal(ContainmentReleaseOutcome.Denied, (await containment.ReleaseAsync(_agent, ForgedRelease(), Ct)).Outcome);
    }

    [Fact]
    public async Task Without_audit_an_agent_stop_denies_and_a_resume_is_refused_and_leaves_the_stop_in_force()
    {
        await using var provider = Compose(new Calls());
        var engine = provider.GetRequiredService<KillSwitchEngine>();
        await engine.WaitUntilStateLoadedAsync(Ct);

        // The engage is accepted without a record; containment is still attempted and its failure is loud, but the stop holds.
        await Assert.ThrowsAsync<PartUnavailableException>(() => engine.EngageAgentAsync("owner", _agent, "test", Ct));
        Assert.False(provider.GetRequiredService<IAgentWakeGate>().Check(Guid.Parse(_agent)).Allowed);

        // The resume cannot be recorded or verified, so it is refused and the agent stays denied.
        await Assert.ThrowsAnyAsync<Exception>(() => engine.ResumeAgentAsync(_agent, "test", ForgedRelease(), Ct));
        Assert.False(provider.GetRequiredService<IAgentWakeGate>().Check(Guid.Parse(_agent)).Allowed);
    }

    [Fact]
    public async Task Without_audit_a_global_stop_engages_and_a_global_resume_throws_and_restores_it()
    {
        await using var provider = Compose(new Calls());
        var engine = provider.GetRequiredService<KillSwitchEngine>();
        await engine.WaitUntilStateLoadedAsync(Ct);

        await engine.EngageGlobalAsync("owner", "test", Ct);
        Assert.False(provider.GetRequiredService<IAgentWakeGate>().Check(Guid.Parse(_agent)).Allowed);

        await Assert.ThrowsAsync<PartUnavailableException>(() => engine.ResumeGlobalAsync("owner", "test", Ct));
        Assert.False(provider.GetRequiredService<IAgentWakeGate>().Check(Guid.Parse(_agent)).Allowed);
    }

    [Fact]
    public async Task Without_identitys_lease_store_token_revocation_throws_instead_of_claiming_success()
    {
        await using var provider = Compose(new Calls(), withRevoker: false);
        var revoker = provider.GetRequiredService<IAgentTokenRevoker>();

        Assert.IsType<UnavailableTokenRevoker>(revoker);
        await Assert.ThrowsAsync<InvalidOperationException>(() => revoker.RevokeAsync(_agent, Ct));
    }

    [Fact]
    public async Task Without_audit_the_canary_sink_and_the_auto_containment_stand_ins_refuse()
    {
        await using var provider = Compose(new Calls());

        Assert.IsType<UnavailableAutoContainmentUndo>(provider.GetRequiredService<IAutoContainmentUndo>());
        var undo = await provider.GetRequiredService<IAutoContainmentUndo>().UndoAsync(_agent, ForgedRelease(), Ct);
        Assert.Equal(AutoContainmentUndoOutcome.ReleaseRefused, undo.Outcome);
        Assert.Equal(ContainmentReleaseOutcome.Denied, undo.Release?.Outcome);
    }

    [Fact]
    public async Task Hosted_services_start_and_stop_without_the_optional_modules()
    {
        await using var provider = Compose(new Calls());

        foreach (var hosted in provider.GetServices<IHostedService>())
        {
            await hosted.StartAsync(Ct);
        }

        foreach (var hosted in provider.GetServices<IHostedService>().Reverse())
        {
            await hosted.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task The_stand_ins_themselves_refuse()
    {
        var part = new DegradedPart("agent-safety", "x", ["IAuditLog"]);

        Assert.False(new UnavailableWakeGate(part).Check(Guid.NewGuid()).Allowed);
        await Assert.ThrowsAsync<PartUnavailableException>(() => new UnavailableAgentStop(part).EngageAsync(_agent, "a", "r", Ct));
        Assert.Equal(ContainmentReleaseOutcome.Denied, (await new UnavailableAgentStop(part).ResumeAsync(_agent, "r", ForgedRelease(), Ct)).Outcome);
        await Assert.ThrowsAsync<PartUnavailableException>(async () =>
            await new UnavailableCanarySink(part).ReportCanaryUseAsync(null!, Ct));
    }
}
