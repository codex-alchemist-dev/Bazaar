using Bazaar.Server.Jobs.IncidentFreeze;
using Bazaar.Server.Kodo.Incidents;
using Cdax.Jobs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Jobs.IncidentFreeze.Tests;

public class JobIncidentFreezeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Claiming_is_allowed_until_an_incident_applies_the_freeze()
    {
        JobIncidentFreeze freeze = new();
        Assert.True(await freeze.MayClaimAsync(Ct));

        await freeze.ApplyAsync("inc-000001", Ct);

        Assert.False(await freeze.MayClaimAsync(Ct));
    }

    [Fact]
    public async Task Apply_is_idempotent_and_the_hold_lifts_only_when_every_incident_is_released()
    {
        JobIncidentFreeze freeze = new();
        await freeze.ApplyAsync("inc-1", Ct);
        await freeze.ApplyAsync("inc-1", Ct);
        await freeze.ApplyAsync("inc-2", Ct);

        await freeze.ReleaseAsync("inc-1", Ct);
        Assert.False(await freeze.MayClaimAsync(Ct));
        await freeze.ReleaseAsync("inc-2", Ct);
        await freeze.ReleaseAsync("inc-2", Ct);

        Assert.True(await freeze.MayClaimAsync(Ct));
    }

    [Fact]
    public void The_component_registers_one_instance_as_listener_and_claim_gate()
    {
        ServiceCollection services = new();
        JobsIncidentFreezeComponent component = new();
        component.AddServices(services, new ConfigurationBuilder().Build());
        component.AddServices(services, new ConfigurationBuilder().Build());
        using ServiceProvider provider = services.BuildServiceProvider();

        JobIncidentFreeze freeze = provider.GetRequiredService<JobIncidentFreeze>();
        Assert.Same(freeze, Assert.Single(provider.GetServices<IKodoFreezeListener>()));
        Assert.Same(freeze, Assert.Single(provider.GetServices<IJobClaimGate>()));
    }

    [Fact]
    public void The_manifest_is_a_provider_with_no_hard_dependency()
    {
        Assert.Equal("jobs-incident-freeze", JobsIncidentFreezeComponent.ManifestDefinition.Id);
        Assert.Empty(JobsIncidentFreezeComponent.ManifestDefinition.DependsOn);
    }
}
