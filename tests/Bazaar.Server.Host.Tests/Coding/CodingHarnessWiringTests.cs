using Bazaar.Server.CodingGit;
using Bazaar.Server.CodingGit.GitHub;
using Bazaar.Server.CodingPermissions;
using Bazaar.Server.CodingPermissions.Git;
using Bazaar.Server.CodingRunner;
using Bazaar.Server.CodingRunner.Handlers;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Identity;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Subagents;
using Bazaar.Server.WebAdmin;
using Cdax.Status;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Host.Tests.Coding;

public sealed class CodingHarnessWiringTests
{
    /// <summary>The Server-owned policy and trace services the harness expects its host to have registered.</summary>
    private static ServiceCollection HostPolicyBase()
    {
        var registry = CapabilityRegistry.Create([]);
        var services = new ServiceCollection();
        services.AddSingleton(registry);
        services.AddSingleton<IToolPolicyEngine>(new ToolPolicyEngine(registry, new InMemoryRateBucketStore(), PolicyOptions.Default));
        services.AddSingleton<IToolCallTrace, InMemoryToolCallTrace>();
        services.AddSingleton<IAgentFreeze, InMemoryAgentFreeze>();
        return services;
    }

    [Fact]
    public void Harness_off_registers_nothing()
    {
        var services = HostPolicyBase();
        var before = services.Count;

        services.AddBazaarCodingHarness(CodingHarnessTestFakes.Config(false));
        services.AddBazaarCodingHarness();

        Assert.Equal(before, services.Count);
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IPushGate));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IHostedService));
    }

    [Fact]
    public async Task Harness_on_with_every_port_bound_passes_the_startup_check_and_resolves()
    {
        var services = HostPolicyBase().AddFakes();
        services.AddBazaarCodingHarness(CodingHarnessTestFakes.Config(true));
        using var provider = services.BuildServiceProvider();

        Assert.Empty(CodingHarnessPorts.Unbound(services));
        foreach (var hosted in provider.GetServices<IHostedService>())
        {
            await hosted.StartAsync(CancellationToken.None);
        }

        Assert.IsType<AgentStatePushSessionDirectory>(provider.GetRequiredService<IPushSessionDirectory>());
        Assert.IsType<ApprovalFilingPushGate>(provider.GetRequiredService<IPushGate>());
        Assert.IsType<ToolPolicyEngineAdapter>(provider.GetRequiredService<IGenericToolPolicy>());
    }

    [Fact]
    public async Task Harness_on_with_a_missing_port_degrades_naming_that_port_and_the_host_still_starts()
    {
        foreach (var port in CodingHarnessPorts.Required)
        {
            var services = HostPolicyBase().AddFakes();
            services.AddBazaarCodingHarness(CodingHarnessTestFakes.Config(true));
            // Some ports are bound by the harness itself; remove every registration of this one to leave exactly it unbound.
            foreach (var descriptor in services.Where(d => d.ServiceType == port).ToList())
            {
                services.Remove(descriptor);
            }

            Assert.Equal([port.Name], CodingHarnessPorts.Unbound(services));

            using var provider = services.BuildServiceProvider();
            var availability = provider.GetRequiredService<CodingHarnessAvailability>();
            Assert.False(availability.Active);

            foreach (var hosted in provider.GetServices<IHostedService>())
            {
                await hosted.StartAsync(CancellationToken.None); // never throws: degrade, not fail
            }

            Assert.True(availability.Checked);
            Assert.False(availability.Active);
            Assert.Equal([port.Name], availability.Unbound);

            var health = Assert.Single(await Assert.Single(provider.GetServices<IAdminHealthSource>()).GetAsync(CancellationToken.None));
            Assert.Equal("coding-harness", health.Name);
            Assert.Equal(HealthState.Degraded, health.State);
            Assert.Contains(port.Name, health.Detail);
            Assert.Contains("Coding:Harness:Enabled", health.Detail);
        }
    }

    [Fact]
    public async Task Harness_on_with_every_port_bound_reports_healthy()
    {
        var services = HostPolicyBase().AddFakes();
        services.AddBazaarCodingHarness(CodingHarnessTestFakes.Config(true));
        using var provider = services.BuildServiceProvider();
        foreach (var hosted in provider.GetServices<IHostedService>())
        {
            await hosted.StartAsync(CancellationToken.None);
        }

        Assert.True(provider.GetRequiredService<CodingHarnessAvailability>().Active);
        var health = Assert.Single(await Assert.Single(provider.GetServices<IAdminHealthSource>()).GetAsync(CancellationToken.None));
        Assert.Equal(HealthState.Healthy, health.State);
        Assert.Null(health.Detail);
    }

    [Fact]
    public async Task A_quarantined_agent_has_no_push_session()
    {
        var directory = new AgentStatePushSessionDirectory(new QuarantinedAgents(), new NoRecords());
        var request = new PushGateRequest("agent-1", new RepoRef("repo-1", "main"), BranchName.ForTask("task-1"), "gc-1", "task-1");

        Assert.Null(await directory.FindAsync(request, CancellationToken.None));
    }

    private sealed class QuarantinedAgents : IAgentStateReader
    {
        public Bazaar.Server.Security.Taint.SessionTaint TaintFor(string agentId) => Bazaar.Server.Security.Taint.SessionTaint.Clean;

        public bool IsQuarantined(string agentId) => true;
    }

    private sealed class NoRecords : IPushSessionRecords
    {
        public ValueTask<PushSessionRecord?> FindAsync(PushGateRequest request, CancellationToken cancellationToken) =>
            ValueTask.FromResult<PushSessionRecord?>(null);
    }
}
