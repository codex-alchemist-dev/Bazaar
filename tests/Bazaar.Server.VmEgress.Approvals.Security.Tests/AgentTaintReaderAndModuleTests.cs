using System.Collections.Immutable;
using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.Taint;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmEgress.Approvals.Security.Tests;

public sealed class AgentTaintReaderAndModuleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(TaintState.Clean, false)]
    [InlineData(TaintState.Soft, false)]
    [InlineData(TaintState.Hard, true)]
    public async Task Only_hard_taint_counts(TaintState state, bool expected)
    {
        var reader = new AgentTaintReader(new FixedLookup(state));

        Assert.Equal(expected, await reader.IsHardTaintedAsync("agent-1", Ct));
    }

    [Fact]
    public async Task Lookup_failure_propagates()
    {
        var reader = new AgentTaintReader(new ThrowingLookup());

        await Assert.ThrowsAsync<TimeoutException>(async () => await reader.IsHardTaintedAsync("agent-1", Ct));
    }

    [Fact]
    public async Task Missing_lookup_throws()
    {
        var reader = new AgentTaintReader(null);

        await Assert.ThrowsAsync<Bazaar.Degradation.PartUnavailableException>(async () => await reader.IsHardTaintedAsync("agent-1", Ct));
    }

    [Fact]
    public async Task Registration_order_does_not_matter_and_wins_over_the_defaults()
    {
        foreach (var adaptersFirst in new[] { true, false })
        {
            var services = new ServiceCollection();
            services.AddSingleton<IAuditLog>(new NullAudit());
            services.AddSingleton<IAgentSessionTaintReader>(new FixedLookup(TaintState.Clean));
            services.AddSingleton<IApprovalStore>(new InMemoryApprovalStore());
            if (adaptersFirst)
            {
                services.AddBazaarVmEgressApprovalsSecurity();
                services.AddBazaarVmEgressApprovals();
            }
            else
            {
                services.AddBazaarVmEgressApprovals();
                services.AddBazaarVmEgressApprovalsSecurity();
            }

            await using var sp = services.BuildServiceProvider();

            Assert.IsType<ApprovalServiceEgressApprovalPort>(sp.GetRequiredService<IEgressApprovalPort>());
            Assert.IsType<AgentTaintReader>(sp.GetRequiredService<IEgressTaintReader>());
            Assert.IsType<EgressApprovalGate>(sp.GetRequiredService<IEgressApprovalGate>());
        }
    }

    [Fact]
    public async Task Gate_denies_when_the_host_has_not_registered_the_approvals_service()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IAuditLog>(new NullAudit());
        services.AddBazaarVmEgressApprovalsSecurity();
        services.AddBazaarVmEgressApprovals();
        await using var sp = services.BuildServiceProvider();

        var state = await sp.GetRequiredService<IEgressApprovalGate>().RequestGrowthAsync("agent-1", ["a.example"], 2, Ct);

        Assert.Equal(EgressApprovalState.Denied, state);
    }

    [Fact]
    public async Task Without_security_the_port_throws_part_unavailable_for_request_and_consume_and_the_manifest_is_soft()
    {
        Assert.Empty(VmEgressApprovalsSecurityComponent.ManifestDefinition.DependsOn);
        Assert.Equal(["security"], VmEgressApprovalsSecurityComponent.ManifestDefinition.SoftDependsOn);

        var services = new ServiceCollection();
        services.AddBazaarVmEgressApprovalsSecurity();
        await using var sp = services.BuildServiceProvider();

        // The port and the taint reader resolve (the host starts); using them is refused.
        var port = sp.GetRequiredService<IEgressApprovalPort>();
        await Assert.ThrowsAsync<Bazaar.Degradation.PartUnavailableException>(() =>
            port.RequestOrGetAsync(new EgressApprovalRequest("agent-1", ["a.example"], "key", 2), Ct));
        await Assert.ThrowsAsync<Bazaar.Degradation.PartUnavailableException>(() => port.ConsumeAsync(Guid.NewGuid(), Ct));
        await Assert.ThrowsAsync<Bazaar.Degradation.PartUnavailableException>(async () =>
            await sp.GetRequiredService<IEgressTaintReader>().IsHardTaintedAsync("agent-1", Ct));
    }

    private sealed class FixedLookup(TaintState state) : IAgentSessionTaintReader
    {
        public ValueTask<TaintState> GetActiveTaintAsync(string agentId, CancellationToken ct = default) => ValueTask.FromResult(state);
    }

    private sealed class ThrowingLookup : IAgentSessionTaintReader
    {
        public ValueTask<TaintState> GetActiveTaintAsync(string agentId, CancellationToken ct = default) => throw new TimeoutException();
    }

    private sealed class NullAudit : IAuditLog
    {
        public Task AppendAsync(AuditEntry e, CancellationToken ct = default) => Task.CompletedTask;
    }

    [Fact]
    public async Task The_decider_taint_source_is_registered_and_reads_the_same_security_taint()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IAgentSessionTaintReader>(new FixedLookup(TaintState.Hard));
        services.AddBazaarVmEgressApprovalsSecurity();
        using var sp = services.BuildServiceProvider();

        var source = sp.GetRequiredService<IEgressRequestTaintSource>();

        Assert.True(await source.IsHardTaintedAsync("agent-1", Ct));
    }

    [Fact]
    public async Task Without_a_session_taint_reader_the_decider_taint_source_throws_so_the_decision_is_refused()
    {
        var services = new ServiceCollection();
        services.AddBazaarVmEgressApprovalsSecurity();
        using var sp = services.BuildServiceProvider();

        await Assert.ThrowsAsync<Bazaar.Degradation.PartUnavailableException>(async () => await sp.GetRequiredService<IEgressRequestTaintSource>().IsHardTaintedAsync("agent-1", Ct));
    }
}
