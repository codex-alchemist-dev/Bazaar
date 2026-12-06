using Bazaar.Degradation;
using Bazaar.Server.AgentSafety.Containment;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.KillSwitch;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.AgentSafety.AutoContainment;

/// <summary>Registration for automatic containment. Not part of the module's default wiring.</summary>
public static class AutoContainmentServiceCollectionExtensions
{
    /// <summary>
    /// Registers the auto-containment service, its undo, an Unavailable record store (no database) and a null notice sink (all TryAdd, so durable
    /// or real ones registered first win), and validates <see cref="AutoContainmentOptions"/> on start. The caller registers
    /// <c>IAnomalyAlertSource</c>, <c>KillSwitchEngine</c> (or its own <see cref="IAgentStop"/>), <c>IContainmentStateStore</c>,
    /// <c>IAuditLog</c> and <c>TimeProvider</c>.
    /// </summary>
    public static IServiceCollection AddBazaarAutoContainment(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOptions<AutoContainmentOptions>().ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<AutoContainmentOptions>, AutoContainmentOptionsValidator>());
        services.TryAddSingleton(TimeProvider.System);
        // No database: the Unavailable stand-in (no record is kept; containment still engages). AddBazaarAgentSafetyPostgres replaces it.
        services.TryAddSingleton<IContainmentRecordStore>(sp => new UnavailableContainmentRecordStore(AgentSafetyDegradation.Report(sp, "containment-records")));
        services.TryAddSingleton<INoticeSink, NullNoticeSink>();
        // Without the kill switch engine no stop can be engaged and no release is accepted. Without the audit log nothing is undone.
        services.TryAddSingletonOrUnavailable<IAgentStop>(
            "agent-safety",
            "agent-stop",
            [typeof(KillSwitchEngine)],
            sp => new KillSwitchAgentStop(sp.GetRequiredService<KillSwitchEngine>()),
            part => new UnavailableAgentStop(part));
        services.TryAddSingletonOrUnavailable<IAutoContainmentUndo>(
            "agent-safety",
            "auto-containment-undo",
            [typeof(IAuditLog)],
            sp => ActivatorUtilities.CreateInstance<AutoContainmentUndo>(sp),
            _ => new UnavailableAutoContainmentUndo());
        if (!services.Any(d => d.ServiceType == typeof(AutoContainmentService)))
        {
            services.AddSingleton<AutoContainmentService>();
            // The sweeper idles without the audit log and the contained-agent store: detection-driven stops are off, the manual kill switch is not.
            services.AddHostedServiceOrIdle(
                "agent-safety",
                "auto-containment",
                [typeof(IAuditLog), typeof(IContainmentStateStore)],
                sp => sp.GetRequiredService<AutoContainmentService>());
        }
        return services;
    }
}
