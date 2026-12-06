using Bazaar.InstalledModules;
using Bazaar.Server.InstalledModules.IncidentFreeze;
using Bazaar.Server.Kodo.Incidents;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.InstalledModules.IncidentFreeze.Tests;

public class InstalledModulesIncidentFreezeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Changes_are_allowed_until_an_incident_applies_the_freeze_then_blocked_with_a_code()
    {
        InstalledModulesIncidentFreeze freeze = new();
        Assert.Null(freeze.Refusal());

        await freeze.ApplyAsync("inc-000001", Ct);

        Assert.Equal(InstalledModulesIncidentFreeze.Reason, freeze.Refusal());
    }

    [Fact]
    public async Task The_hold_lifts_only_when_every_incident_is_released()
    {
        InstalledModulesIncidentFreeze freeze = new();
        await freeze.ApplyAsync("inc-1", Ct);
        await freeze.ApplyAsync("inc-1", Ct);
        await freeze.ApplyAsync("inc-2", Ct);

        await freeze.ReleaseAsync("inc-1", Ct);
        Assert.NotNull(freeze.Refusal());
        await freeze.ReleaseAsync("inc-2", Ct);
        await freeze.ReleaseAsync("inc-2", Ct);

        Assert.Null(freeze.Refusal());
    }

    [Fact]
    public void The_component_registers_one_instance_as_listener_and_gate()
    {
        ServiceCollection services = new();
        InstalledModulesIncidentFreezeComponent component = new();
        component.AddServices(services, new ConfigurationBuilder().Build());
        component.AddServices(services, new ConfigurationBuilder().Build());
        using ServiceProvider provider = services.BuildServiceProvider();

        InstalledModulesIncidentFreeze freeze = provider.GetRequiredService<InstalledModulesIncidentFreeze>();
        Assert.Same(freeze, Assert.Single(provider.GetServices<IKodoFreezeListener>()));
        Assert.Same(freeze, Assert.Single(provider.GetServices<IInstalledModulesGate>()));
    }

    [Fact]
    public void The_manifest_is_a_provider_with_no_hard_dependency()
    {
        Assert.Equal("installed-modules-incident-freeze", InstalledModulesIncidentFreezeComponent.ManifestDefinition.Id);
        Assert.Empty(InstalledModulesIncidentFreezeComponent.ManifestDefinition.DependsOn);
    }
}
