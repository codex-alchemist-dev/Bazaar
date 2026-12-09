using Bazaar.Server.Kodo.Incidents;
using Bazaar.Server.Mail.IncidentFreeze;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Mail.IncidentFreeze.Tests;

public class MailIncidentFreezeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Sending_is_allowed_until_an_incident_applies_the_freeze()
    {
        MailIncidentFreeze freeze = new();
        Assert.True(await freeze.MaySendAsync(Ct));

        await freeze.ApplyAsync("inc-000001", Ct);

        Assert.False(await freeze.MaySendAsync(Ct));
    }

    [Fact]
    public async Task Apply_is_idempotent_and_the_hold_lifts_only_when_every_incident_is_released()
    {
        MailIncidentFreeze freeze = new();
        await freeze.ApplyAsync("inc-1", Ct);
        await freeze.ApplyAsync("inc-1", Ct);
        await freeze.ApplyAsync("inc-2", Ct);

        await freeze.ReleaseAsync("inc-1", Ct);
        Assert.False(await freeze.MaySendAsync(Ct));
        await freeze.ReleaseAsync("inc-2", Ct);
        await freeze.ReleaseAsync("inc-2", Ct);

        Assert.True(await freeze.MaySendAsync(Ct));
    }

    [Fact]
    public void The_component_registers_one_instance_as_listener_and_send_gate()
    {
        ServiceCollection services = new();
        MailIncidentFreezeComponent component = new();
        component.AddServices(services, new ConfigurationBuilder().Build());
        component.AddServices(services, new ConfigurationBuilder().Build());
        using ServiceProvider provider = services.BuildServiceProvider();

        MailIncidentFreeze freeze = provider.GetRequiredService<MailIncidentFreeze>();
        Assert.Same(freeze, Assert.Single(provider.GetServices<IKodoFreezeListener>()));
        Assert.Same(freeze, Assert.Single(provider.GetServices<IMailSendGate>()));
    }

    [Fact]
    public void The_manifest_is_a_provider_with_no_hard_dependency()
    {
        Assert.Equal("mail-incident-freeze", MailIncidentFreezeComponent.ManifestDefinition.Id);
        Assert.Empty(MailIncidentFreezeComponent.ManifestDefinition.DependsOn);
    }
}
