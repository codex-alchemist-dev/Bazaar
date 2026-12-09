using Bazaar.Degradation;
using Bazaar.Server.Identity;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.Leases;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.KillSwitch;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.CredentialBroker;

/// <summary>
/// The credential broker's composition (doc 48 section 10). Defaults fail closed: with no database the revocation and rotation-state
/// stores are unavailable stand-ins and the broker resolves to <see cref="UnavailableCredentialBroker"/>; with no grant source nothing
/// can be leased; with no rotatable classes nothing rotates. There is no in-memory fallback. The host still starts and health shows the
/// degraded part.
/// </summary>
public static class CredentialBrokerModule
{
    /// <summary>The component id used on health entries.</summary>
    public const string ModuleId = "credential-broker";

    /// <summary>Registers the broker, the rotation service and its scheduler. Register real stores and classes before this call.</summary>
    public static IServiceCollection AddBazaarCredentialBroker(this IServiceCollection services, CredentialBrokerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(options ?? new CredentialBrokerOptions());
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IAgentGrantSource, DenyAllAgentGrantSource>();
        services.TryAddSingleton<IBrokerRevocationStore>(sp => new UnavailableBrokerRevocationStore(
            DatabaseDegradation.Report(sp, ModuleId, "revocation-store", "credential broker durable store")));
        services.TryAddSingleton<IRotationStateStore>(sp => new UnavailableRotationStateStore(
            DatabaseDegradation.Report(sp, ModuleId, "rotation-state-store", "credential broker durable store")));

        // Lazy audit so the module resolves when the audit log is missing; the broker then resolves to the unavailable stand-in.
        services.TryAddSingletonOrUnavailable<ICredentialBroker>(
            ModuleId,
            "broker",
            [typeof(IAuditLog), typeof(ICredentialLeaseStore), typeof(ICredentialDirectory), typeof(IGitHubAppTokenPort), typeof(IKillSwitchReader), typeof(IAgentStateReader)],
            sp => sp.GetRequiredService<IBrokerRevocationStore>() is UnavailableBrokerRevocationStore down
                ? new UnavailableCredentialBroker(down.Part)
                : new CredentialBroker(
                    sp.GetRequiredService<CredentialBrokerOptions>(),
                    sp.GetRequiredService<ICredentialLeaseStore>(),
                    sp.GetRequiredService<ICredentialDirectory>(),
                    sp.GetRequiredService<IAgentGrantSource>(),
                    sp.GetRequiredService<IGitHubAppTokenPort>(),
                    sp.GetRequiredService<IKillSwitchReader>(),
                    sp.GetRequiredService<IBrokerRevocationStore>(),
                    sp.GetRequiredService<IAgentStateReader>(),
                    new BrokerAuditor(sp.GetRequiredService<IAuditLog>(), sp.GetRequiredService<TimeProvider>()),
                    sp.GetRequiredService<TimeProvider>(),
                    sp.GetServices<ILeaseObserver>(),
                    sp.GetServices<IBrokerLeaseKindHandler>()),
            part => new UnavailableCredentialBroker(part));

        services.TryAddSingletonOrUnavailable<ICredentialRotationService>(
            ModuleId,
            "rotation",
            [typeof(IAuditLog)],
            sp => new CredentialRotationService(
                sp.GetServices<IRotatableSecretClass>(),
                sp.GetRequiredService<IRotationStateStore>(),
                sp.GetRequiredService<CredentialBrokerOptions>(),
                new BrokerAuditor(sp.GetRequiredService<IAuditLog>(), sp.GetRequiredService<TimeProvider>()),
                sp.GetRequiredService<TimeProvider>()),
            part => new UnavailableRotationService(part));

        services.AddHostedService(sp => new RotationScheduler(
            sp.GetRequiredService<ICredentialRotationService>(),
            sp.GetRequiredService<TimeProvider>(),
            RotationScheduler.DefaultCheckInterval));
        return services;
    }
}

/// <summary><see cref="ICredentialRotationService"/> for a host with no audit log. Nothing is rotated, and the schedule finds nothing due.</summary>
internal sealed class UnavailableRotationService(DegradedPart part) : ICredentialRotationService
{
    /// <inheritdoc />
    public Task<RotationResult> RotateAsync(string secretClass, RotationTrigger trigger, CancellationToken ct = default) =>
        Task.FromResult(new RotationResult(secretClass, RotationOutcome.Unavailable, part.Name + " is " + part.Reason));

    /// <inheritdoc />
    public Task<IReadOnlyList<RotationResult>> RunDueAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<RotationResult>>([]);
}
