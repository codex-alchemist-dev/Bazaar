using Bazaar.Server.Alerts;
using Bazaar.Server.Components.Backup.Recovery;
using Bazaar.Server.DeviceEnrolment;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.OwnerRecovery;

/// <summary>
/// Owner recovery quorum wiring (doc 48 sections 7 and 7a). Optional: with the Alerts module absent the alert sink refuses and the
/// recovery cannot start; with Device Enrolment absent the new-device step is unavailable. Nothing here persists secrets.
/// </summary>
public sealed class OwnerRecoveryComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "owner-recovery",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["backup"],
        SoftDependsOn: ["alerts"],
        Provides: ["owner-recovery"],
        Description: "Owner recovery quorum glue: hands out Shamir shares, raises the recovery alert and enrols the new owner device after recovery.",
        Tags: ["backup", "recovery", "security"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, OwnerRecoverySettingContribution>());
        services.TryAddSingleton<IRecoveryAlertSink>(sp =>
            sp.GetService<IAlertPublisher>() is { } publisher ? new AlertsRecoveryAlertSink(publisher) : new RefusingRecoveryAlertSink());
        services.AddSingleton(sp => configuration.GetSection(QuorumSettings.SectionName).Get<QuorumSettings>() ?? new QuorumSettings());
    }
}

/// <summary>Fail-closed sink used when no Alerts module is installed: a recovery must not start unannounced.</summary>
public sealed class RefusingRecoveryAlertSink : IRecoveryAlertSink
{
    /// <inheritdoc />
    public Task SendAsync(IReadOnlyList<RecoveryAlert> alerts, CancellationToken ct = default) =>
        throw new InvalidOperationException("No Alerts module is installed, so owner recovery alerts cannot be sent and recovery is refused.");
}
