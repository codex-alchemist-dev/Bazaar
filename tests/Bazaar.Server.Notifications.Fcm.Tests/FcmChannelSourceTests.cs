using Bazaar.Server.Notifications.Fcm;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Notifications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Notifications.Fcm.Tests;

/// <summary>The FCM channel's enable rule (doc 94 is silent; the rule follows FcmOptions): an unconfigured channel registers nothing.</summary>
public sealed class FcmChannelSourceTests
{
    private static ServiceCollection Compose(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        new FcmNotificationsComponent().AddServices(services, configuration);
        return services;
    }

    [Fact]
    public void An_unconfigured_fcm_component_registers_no_channel()
    {
        var services = Compose([]);

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IChannel));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(FcmWakeChannelOwner));
    }

    [Fact]
    public void A_configured_fcm_component_registers_the_channel_under_its_id()
    {
        var services = Compose(new()
        {
            [FcmOptions.ProjectIdSetting] = "example-project",
            [FcmOptions.ServiceAccountFileSetting] = "/nonexistent/service-account.json",
        });

        Assert.Contains(services, d => d.ServiceType == typeof(IChannel));
    }

    [Fact]
    public void A_source_with_only_a_project_id_is_not_configured()
    {
        Assert.False(FcmWakeChannelOwner.IsConfigured(new FcmOptions("example-project", null)));
    }

    [Fact]
    public void A_blank_setting_does_not_count_as_configured()
    {
        Assert.False(FcmWakeChannelOwner.IsConfigured(new FcmOptions("  ", "/etc/bazaar/fcm.json")));
    }

    [Fact]
    public void Both_settings_present_is_configured()
    {
        Assert.True(FcmWakeChannelOwner.IsConfigured(new FcmOptions("example-project", "/etc/bazaar/fcm.json")));
    }
}
