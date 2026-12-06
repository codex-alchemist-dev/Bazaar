using Bazaar.Server.Alerts;
using Cdax.Jobs;
using Cdax.Kodo.Modules;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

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

    [Fact]
    public async Task Without_the_store_provider_the_module_is_degraded_not_failing()
    {
        var services = new ServiceCollection();
        new AlertsComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var sp = services.BuildServiceProvider();

        // Nothing throws when the host resolves what the module registered.
        Assert.Same(NullAlertPublisher.Instance, sp.GetRequiredService<IAlertPublisher>());
        var handler = Assert.Single(sp.GetServices<IJobHandler>());
        await handler.HandleAsync(null!, CancellationToken.None);
        var fallback = sp.GetServices<IHostedService>().OfType<AlertSweepFallbackService>().Single();
        await fallback.StartAsync(CancellationToken.None);
        await fallback.StopAsync(CancellationToken.None);

        // Health says why: the store seam is not wired, so readiness warns.
        var ready = await sp.GetRequiredService<IModuleHealth>().ReadinessAsync(CancellationToken.None);
        Assert.Equal(HealthStatus.Warn, ready.Status);
        Assert.Contains("store", ready.Reason ?? string.Join(' ', ready.Facts?.Keys ?? []), StringComparison.Ordinal);
    }
}
