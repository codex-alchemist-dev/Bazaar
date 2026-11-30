using Bazaar.Server.Kodo.Incidents;
using Bazaar.Server.Settings;
using Bazaar.Server.Settings.IncidentFreeze;
using Cdax.Kodo.Incidents;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Settings.IncidentFreeze.Tests;

public class SettingIncidentFreezeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Writes_are_allowed_until_an_incident_applies_the_freeze_then_refused_with_a_code()
    {
        SettingIncidentFreeze freeze = new();
        Assert.Null(await freeze.RefusalAsync("any.key", "owner", Ct));

        await freeze.ApplyAsync("inc-000001", Ct);

        Assert.Equal(SettingIncidentFreeze.Reason, await freeze.RefusalAsync("any.key", "owner", Ct));
    }

    [Fact]
    public async Task A_key_on_the_incident_allowlist_may_still_change()
    {
        SettingIncidentFreeze freeze = new(() => new HashSet<string> { "kodo.recover.unattended" });
        await freeze.ApplyAsync("inc-1", Ct);

        Assert.Null(await freeze.RefusalAsync("kodo.recover.unattended", "owner", Ct));
        Assert.NotNull(await freeze.RefusalAsync("gateway.default_route", "owner", Ct));
    }

    [Fact]
    public async Task The_hold_lifts_only_when_every_incident_is_released()
    {
        SettingIncidentFreeze freeze = new();
        await freeze.ApplyAsync("inc-1", Ct);
        await freeze.ApplyAsync("inc-1", Ct);
        await freeze.ApplyAsync("inc-2", Ct);

        await freeze.ReleaseAsync("inc-1", Ct);
        Assert.NotNull(await freeze.RefusalAsync("k", "a", Ct));
        await freeze.ReleaseAsync("inc-2", Ct);
        await freeze.ReleaseAsync("inc-2", Ct);

        Assert.Null(await freeze.RefusalAsync("k", "a", Ct));
    }

    [Fact]
    public async Task The_component_registers_one_instance_as_listener_and_gate_and_reads_the_allowlist_from_the_incident_options()
    {
        ServiceCollection services = new();
        services.AddSingleton(new IncidentOptions { ConfigAllowlist = new HashSet<string> { "ok.key" } });
        SettingsIncidentFreezeComponent component = new();
        component.AddServices(services, new ConfigurationBuilder().Build());
        component.AddServices(services, new ConfigurationBuilder().Build());
        using ServiceProvider provider = services.BuildServiceProvider();

        SettingIncidentFreeze freeze = provider.GetRequiredService<SettingIncidentFreeze>();
        Assert.Same(freeze, Assert.Single(provider.GetServices<IKodoFreezeListener>()));
        Assert.Same(freeze, Assert.Single(provider.GetServices<ISettingWriteGate>()));
        await freeze.ApplyAsync("inc-1", Ct);
        Assert.Null(await freeze.RefusalAsync("ok.key", "a", Ct));
        Assert.NotNull(await freeze.RefusalAsync("other.key", "a", Ct));
    }

    [Fact]
    public void The_manifest_is_a_provider_with_no_hard_dependency()
    {
        Assert.Equal("settings-incident-freeze", SettingsIncidentFreezeComponent.ManifestDefinition.Id);
        Assert.Empty(SettingsIncidentFreezeComponent.ManifestDefinition.DependsOn);
    }
}
