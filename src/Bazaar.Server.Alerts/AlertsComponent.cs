using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Alerts;

/// <summary>
/// The Alert module (docs/design/96). Registers the settings and the pure life-cycle core. Every dependency is soft: without
/// Notifications, Jobs, Tabula, GC or Kodo the module degrades (doc 96 section 9) and producers keep their own paths. The store is the
/// Postgres provider's (WP-A3); until it lands the module ships disabled by default, and flips to enabled with it.
/// </summary>
public sealed class AlertsComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "alerts",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["notifications", "jobs", "tabula", "settings", "gc", "kodo"],
        Provides: ["alerts.publish", "alerts.subscribe"],
        EnabledByDefault: false,
        Description: "Alerts: named tiers, one acknowledge and resolve life cycle, and reminders in the right GCs.",
        Tags: ["alerts", "company"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, AlertSettingContribution>());
        services.TryAddSingleton(AlertTierRegistry.Default);
        services.TryAddSingleton(sp =>
        {
            var tiers = sp.GetRequiredService<AlertTierRegistry>();
            return new AlertLifecycle(tiers, key => AlertDefaultPolicies.For(key, tiers), TimeSpan.FromHours(AlertSettings.SnoozeMaxHours.Default));
        });
    }
}
