using Bazaar.Server.Gc.Read;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Setup.FirstRun;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Jobs;
using Cdax.Notifications;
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
        // Without the store provider the module degrades: publishing is a no-op and health reports the store as not wired (doc 96 section 9).
        services.AddModuleHealth(Manifest, ModuleProbe.Of("store", sp => sp.GetService<IAlertStore>() is null ? ProbeOutcome.NotWired : ProbeOutcome.Ok));
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, AlertSettingContribution>());
        // Its own registry, not the shared static: the settings bridge swaps the tier set when the operator changes alerts.tiers.
        services.TryAddSingleton(_ => AlertTierRegistry.CreateShipped());
        services.TryAddSingleton<AlertRuntimeSettings>();
        services.TryAddSingleton(new AlertGcOptions());
        services.TryAddSingleton(sp => new AlertPolicySource(sp.GetRequiredService<AlertTierRegistry>()));
        services.TryAddSingleton<IAlertPolicyProvider>(sp => sp.GetRequiredService<AlertPolicySource>());
        services.TryAddSingleton(sp =>
        {
            var tiers = sp.GetRequiredService<AlertTierRegistry>();
            var policies = sp.GetRequiredService<IAlertPolicyProvider>();
            return new AlertLifecycle(tiers, policies.PolicyFor, TimeSpan.FromHours(AlertSettings.SnoozeMaxHours.Default), sp.GetRequiredService<AlertRuntimeSettings>());
        });

        // The settings bridge (doc 96 section 11) needs the host's setting store. Without one the shipped defaults stay.
        services.TryAddSingleton<IAlertSettingsRefresher>(sp => sp.GetService<ISettingStore>() is { } store
            ? new AlertSettingsBridge(store, sp.GetRequiredService<AlertTierRegistry>(), sp.GetRequiredService<AlertPolicySource>(), sp.GetService<IAlertStore>(), sp.GetService<AlertGcLines>(), sp.GetService<ILogger<AlertSettingsBridge>>(), sp.GetRequiredService<AlertRuntimeSettings>())
            : NoSettingsRefresher.Instance);

        // The store is the Postgres provider's. Without it the publisher is a no-op and the module is inert (doc 96 section 9).
        services.TryAddSingleton<AlertService>(sp => new AlertService(
            sp.GetRequiredService<AlertLifecycle>(),
            sp.GetRequiredService<IAlertStore>(),
            sp.GetServices<IAlertSubscriber>(),
            sp.GetService<TimeProvider>(),
            sp.GetService<ILogger<AlertService>>(),
            AlertSettings.PublishPerMinute.Default,
            sp.GetRequiredService<AlertRuntimeSettings>()));
        services.TryAddSingleton<IAlertPublisher>(sp => sp.GetService<IAlertStore>() is null ? NullAlertPublisher.Instance : sp.GetRequiredService<AlertService>());
        services.TryAddSingleton<IAlertActions>(sp => sp.GetRequiredService<AlertService>());
        services.TryAddSingleton(sp => new AlertReminderSweep(
            sp.GetRequiredService<AlertLifecycle>(),
            sp.GetRequiredService<IAlertStore>(),
            sp.GetRequiredService<AlertService>(),
            null,
            sp.GetService<TimeProvider>(),
            sp.GetService<ILogger<AlertReminderSweep>>(),
            sp.GetServices<IAlertReminderSink>(),
            sp.GetRequiredService<AlertTierRegistry>(),
            sp.GetRequiredService<IAlertSettingsRefresher>(),
            sp.GetRequiredService<AlertRuntimeSettings>()));

        // Reminders run on the Jobs module's recurring job; without Jobs an in-process timer takes over.
        services.AddSingleton(new RecurringJob(AlertSweepJobHandler.JobKind, TimeSpan.FromMinutes(1)));
        services.AddSingleton<IJobHandler>(sp => new AlertSweepJobHandler(sp.GetService<IAlertStore>() is null ? null : sp.GetRequiredService<AlertReminderSweep>()));
        services.AddHostedService<AlertSweepFallbackService>();

        // GC lines: one append-only system event per change and one folded line per GC per pass. Without the GC module there are none.
        services.TryAddSingleton(sp => sp.GetService<IGcLogWriter>() is { } gcWriter
            ? new AlertGcLines(gcWriter, sp.GetRequiredService<AlertTierRegistry>(), sp.GetService<IGeneralGcReader>(), sp.GetService<IGcLogReader>(), sp.GetService<AlertGcOptions>(), sp.GetRequiredService<IAlertPolicyProvider>())
            : null!);
        services.AddSingleton<IAlertSubscriber>(sp => sp.GetService<AlertGcLines>() is { } lines ? lines : NoAuditSubscriber.Instance);
        services.AddSingleton<IAlertReminderSink>(sp => sp.GetService<AlertGcLines>() is { } lines ? lines : NoReminderSink.Instance);

        // Push and email reminders go through the Notifications channel registry (doc 94) by the tier policy's channels. Without a
        // registry the sink is a no-op, and the pane and GC lines still work (doc 96 section 9).
        services.AddSingleton<IAlertReminderSink>(sp => sp.GetService<INotificationChannelRegistry>() is { } registry
            ? new NotificationChannelReminderSink(registry, sp.GetRequiredService<IAlertPolicyProvider>(), sp.GetService<ILogger<NotificationChannelReminderSink>>())
            : NoReminderSink.Instance);

        // The audit copy goes to Tabula's log when it is composed; absent, alert events live only in alert_event.
        services.AddSingleton<IAlertSubscriber>(sp => sp.GetService<IAuditLog>() is { } audit ? new AlertAuditSubscriber(audit) : NoAuditSubscriber.Instance);
    }
}

internal sealed class NoSettingsRefresher : IAlertSettingsRefresher
{
    public static NoSettingsRefresher Instance { get; } = new();

    public ValueTask RefreshAsync(CancellationToken ct = default) => ValueTask.CompletedTask;
}

internal sealed class NoReminderSink : IAlertReminderSink
{
    public static NoReminderSink Instance { get; } = new();

    public ValueTask DeliverAsync(AlertReminderLine line, IReadOnlyList<AlertRecord> alerts, CancellationToken ct = default) => ValueTask.CompletedTask;
}

internal sealed class NoAuditSubscriber : IAlertSubscriber
{
    public static NoAuditSubscriber Instance { get; } = new();

    public ValueTask OnAlertChangedAsync(AlertRecord alert, AlertEvent change, CancellationToken ct = default) => ValueTask.CompletedTask;
}
