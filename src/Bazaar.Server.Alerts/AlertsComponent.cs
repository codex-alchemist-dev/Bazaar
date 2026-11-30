using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Jobs;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Alerts;

/// <summary>
/// The Alert module (docs/design/96). Registers the settings and the pure life-cycle core. Every dependency is soft: without
/// Notifications, Jobs, Tabula, GC or Kodo the module degrades (doc 96 section 9) and producers keep their own paths. The store is the
/// Postgres provider's (<c>AddBazaarAlertsPostgres</c>). The module is on by default (owner, 2026-11-30); the operator may switch it off.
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

        // The store is the Postgres provider's. Without it the publisher is a no-op and the module is inert (doc 96 section 9).
        services.TryAddSingleton<AlertService>(sp => new AlertService(
            sp.GetRequiredService<AlertLifecycle>(),
            sp.GetRequiredService<IAlertStore>(),
            sp.GetServices<IAlertSubscriber>(),
            sp.GetService<TimeProvider>(),
            sp.GetService<ILogger<AlertService>>(),
            AlertSettings.PublishPerMinute.Default));
        services.TryAddSingleton<IAlertPublisher>(sp => sp.GetService<IAlertStore>() is null ? NullAlertPublisher.Instance : sp.GetRequiredService<AlertService>());
        services.TryAddSingleton<IAlertActions>(sp => sp.GetRequiredService<AlertService>());
        services.TryAddSingleton(sp => new AlertReminderSweep(
            sp.GetRequiredService<AlertLifecycle>(),
            sp.GetRequiredService<IAlertStore>(),
            sp.GetRequiredService<AlertService>(),
            null,
            sp.GetService<TimeProvider>(),
            sp.GetService<ILogger<AlertReminderSweep>>()));

        // Reminders run on the Jobs module's recurring job; without Jobs an in-process timer takes over.
        services.AddSingleton(new RecurringJob(AlertSweepJobHandler.JobKind, TimeSpan.FromMinutes(1)));
        services.AddSingleton<IJobHandler>(sp => new AlertSweepJobHandler(sp.GetRequiredService<AlertReminderSweep>()));
        services.AddHostedService<AlertSweepFallbackService>();

        // The audit copy goes to Tabula's log when it is composed; absent, alert events live only in alert_event.
        services.AddSingleton<IAlertSubscriber>(sp => sp.GetService<IAuditLog>() is { } audit ? new AlertAuditSubscriber(audit) : NoAuditSubscriber.Instance);
    }
}

internal sealed class NoAuditSubscriber : IAlertSubscriber
{
    public static NoAuditSubscriber Instance { get; } = new();

    public ValueTask OnAlertChangedAsync(AlertRecord alert, AlertEvent change, CancellationToken ct = default) => ValueTask.CompletedTask;
}
