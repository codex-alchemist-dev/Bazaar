using Bazaar.Server.Alerts;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Alerts.Tests;

public sealed class AlertsComponentTests
{
    [Fact]
    public void Manifest_is_on_by_default_with_only_soft_dependencies()
    {
        var m = AlertsComponent.ManifestDefinition;
        Assert.Equal("alerts", m.Id);
        Assert.Empty(m.DependsOn);
        Assert.Contains("alerts.publish", m.Provides!);
        Assert.Contains("alerts.subscribe", m.Provides!);
        Assert.True(m.EnabledByDefault);
    }

    [Fact]
    public void Component_registers_settings_and_the_lifecycle()
    {
        var services = new ServiceCollection();
        new AlertsComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var sp = services.BuildServiceProvider();
        Assert.Single(sp.GetServices<ISettingContribution>().OfType<AlertSettingContribution>());
        Assert.NotNull(sp.GetRequiredService<AlertLifecycle>());
    }

    [Fact]
    public void Setting_keys_are_unique_alert_prefixed_and_defaults_are_valid()
    {
        var names = AlertSettings.All.Select(s => s.Name).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.All(names, n => Assert.StartsWith("alerts.", n));
        Assert.Equal(AlertTierRegistry.Default.Tiers.Select(t => t.Key), AlertSettings.Tiers.Default);
    }

    [Fact]
    public void Shipped_policy_matches_the_doc()
    {
        var t = AlertTierRegistry.Default;
        Assert.Equal(TimeSpan.FromMinutes(15), AlertDefaultPolicies.For("red", t).OpenInterval);
        Assert.False(AlertDefaultPolicies.For("red", t).QuietApplies);
        Assert.Equal(TimeSpan.FromHours(4), AlertDefaultPolicies.For("yellow", t).OpenInterval);
        Assert.Null(AlertDefaultPolicies.For("green", t).OpenInterval);
    }
}
