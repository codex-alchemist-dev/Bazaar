using Bazaar.Server.Agents.IncidentFreeze;
using Bazaar.Server.Agents.Scheduling;
using Bazaar.Server.Kodo.Incidents;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Agents.IncidentFreeze.Tests;

public class AgentIncidentFreezeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Wakes_are_allowed_until_an_incident_applies_the_freeze()
    {
        AgentIncidentFreeze freeze = new();
        Assert.True((await freeze.CheckAsync(Guid.NewGuid(), Ct)).Allowed);

        await freeze.ApplyAsync("inc-000001", Ct);
        WakeGateDecision denied = await freeze.CheckAsync(Guid.NewGuid(), Ct);

        Assert.False(denied.Allowed);
        Assert.Equal(AgentIncidentFreeze.Reason, denied.Reason);
    }

    [Fact]
    public async Task Apply_is_idempotent_and_release_lifts_it_only_when_every_incident_is_released()
    {
        AgentIncidentFreeze freeze = new();
        await freeze.ApplyAsync("inc-1", Ct);
        await freeze.ApplyAsync("inc-1", Ct);
        await freeze.ApplyAsync("inc-2", Ct);

        await freeze.ReleaseAsync("inc-1", Ct);
        Assert.True(freeze.IsFrozen);
        await freeze.ReleaseAsync("inc-2", Ct);
        await freeze.ReleaseAsync("inc-2", Ct);

        Assert.False(freeze.IsFrozen);
        Assert.True((await freeze.CheckAsync(Guid.NewGuid(), Ct)).Allowed);
    }

    [Fact]
    public void The_component_registers_one_instance_as_listener_and_gate()
    {
        ServiceCollection services = new();
        new AgentsIncidentFreezeComponent().AddServices(services, new ConfigurationBuilder().Build());
        using ServiceProvider provider = services.BuildServiceProvider();

        AgentIncidentFreeze freeze = provider.GetRequiredService<AgentIncidentFreeze>();
        Assert.Same(freeze, Assert.Single(provider.GetServices<IKodoFreezeListener>()));
        Assert.Same(freeze, Assert.Single(provider.GetServices<IAsyncAgentWakeGate>()));
    }

    [Fact]
    public void The_manifest_is_a_provider_with_no_hard_dependency()
    {
        Assert.Equal("agents-incident-freeze", AgentsIncidentFreezeComponent.ManifestDefinition.Id);
        Assert.Empty(AgentsIncidentFreezeComponent.ManifestDefinition.DependsOn);
    }
}
