using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.AuditAnomaly;

/// <summary>
/// Anomaly alerts and auto-containment with undo (docs/design/48-gap-decisions-security-identity.md section 5.6) as an installable
/// module. It is off by default: the kill-switch port, the event source and the notice channels are host adapters that do not
/// exist yet, so there is nothing to contain with and nothing to read until an operator binds them. Every port without a binding
/// fails closed (no store means no containment, no biometric means no undo of a live containment), and the health probes say which
/// port is missing. Automatic containment stays off until the operator turns it on.
/// </summary>
public sealed class AuditAnomalyComponent : ICdaxModule
{
    /// <summary>Configuration key: whether a fired rule applies its actions by itself. Default false.</summary>
    public const string AutoContainmentKey = "Bazaar:AuditAnomaly:AutoContainmentEnabled";

    /// <summary>Configuration key: the undo window. The floor in <see cref="AnomalySettings.UndoWindowFloor"/> still applies.</summary>
    public const string UndoWindowKey = "Bazaar:AuditAnomaly:UndoWindow";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "audit-anomaly",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["audit"],
        Provides: ["feature:audit-anomaly"],
        SoftDependsOn: ["audit-anomaly-biometric", "audit-anomaly-postgres", "audit-anomaly-killswitch", "audit-anomaly-alerts", "audit-anomaly-jobs", "audit-anomaly-scope"],
        EnabledByDefault: false,
        Description: "Anomaly alerts on the audit stream and auto-containment of an agent or session, with an owner-gated undo.",
        Tags: ["audit", "security", "optional"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(
            Manifest,
            ModuleProbe.Of("auditanomaly.store", sp => Bound<IContainmentStore>(sp)),
            ModuleProbe.Of("auditanomaly.containment-port", sp => Bound<IContainmentPort>(sp)),
            ModuleProbe.Of("auditanomaly.event-source", sp => Bound<IAnomalyEventSource>(sp)));
        AddBazaarAuditAnomaly(services, configuration);
    }

    /// <summary>Registers the module's services and fail-closed defaults for every port with no production binding.</summary>
    public static IServiceCollection AddBazaarAuditAnomaly(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        var defaults = new AnomalySettings();
        var settings = defaults with
        {
            AutoContainmentEnabled = bool.TryParse(configuration[AutoContainmentKey], out var auto) ? auto : defaults.AutoContainmentEnabled,
            UndoWindow = TimeSpan.TryParse(configuration[UndoWindowKey], System.Globalization.CultureInfo.InvariantCulture, out var window) ? window : defaults.UndoWindow,
        };
        var problems = settings.Validate();
        if (problems.Count > 0)
            throw new InvalidOperationException("Invalid anomaly settings: " + string.Join(" ", problems));

        services.TryAddSingleton(settings);
        services.TryAddSingleton(TimeProvider.System);
        // No default store, port, source or scope: those are host adapters. Resolving one that is unbound fails with a clear message.
        services.TryAddSingleton<IContainmentStore>(_ => throw Unbound(nameof(IContainmentStore)));
        services.TryAddSingleton<IContainmentPort>(_ => throw Unbound(nameof(IContainmentPort)));
        services.TryAddSingleton<IAnomalyEventSource>(_ => throw Unbound(nameof(IAnomalyEventSource)));
        services.TryAddSingleton<IAgentScopeProvider>(_ => throw Unbound(nameof(IAgentScopeProvider)));
        services.TryAddSingleton<IAnomalyAlertSink>(_ => throw Unbound(nameof(IAnomalyAlertSink)));
        services.TryAddSingleton<IBiometricCheck, FailClosedBiometricCheck>();
        services.TryAddSingleton<ContainmentService>();
        services.TryAddSingleton<AnomalyEvaluator>();
        return services;
    }

    private static ProbeOutcome Bound<T>(IServiceProvider sp) where T : class
    {
        try
        {
            return sp.GetService<T>() is null ? ProbeOutcome.NotWired : ProbeOutcome.Ok;
        }
        catch (InvalidOperationException)
        {
            return ProbeOutcome.NotWired;
        }
    }

    private static InvalidOperationException Unbound(string port) =>
        new($"{port} has no binding. Bind a host adapter for it (doc 48 section 5.6) before using anomaly containment.");
}
