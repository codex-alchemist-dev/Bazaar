using System.Globalization;
using Bazaar.Server.Alerts;
using Bazaar.Server.Biometric;
using Bazaar.Server.Components.Backup.Recovery;
using Bazaar.Server.DeviceEnrolment;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.OwnerRecovery.Http;

/// <summary>
/// The HTTP adapter of owner recovery (doc 48 sections 7 and 7a). Declares identity and edges and the settings of the routes; the host
/// maps them with <see cref="OwnerRecoveryEndpoints.MapBazaarOwnerRecoveryRoutes"/>, which answer 503 until a case store, a member store
/// and the relying party are composed.
/// </summary>
public sealed class OwnerRecoveryHttpComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "owner-recovery-http",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["owner-recovery", "backup"],
        SoftDependsOn: ["wire", "device-enrolment", "alerts", "approvals", "biometric"],
        Provides: ["feature:owner-recovery-http"],
        Description: "HTTP adapter for owner recovery: backup owners start and confirm a recovery with hardware keys, owner devices cancel it. The host maps its routes, which answer 503 until the stores are composed.",
        Tags: ["backup", "security", "integration"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, OwnerRecoveryHttpEndpoints>();

        var options = ReadOptions(configuration);
        services.TryAddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<RecoveryRateLimiter>();
        services.TryAddSingleton<PendingChallenges>();

        // The routes need the coordinator for alerts and the new-device code, not for share delivery, which is a setup step with no default.
        // Without Device Enrolment the factory throws on first use and the routes answer 503.
        services.TryAddSingleton(sp => new OwnerRecoveryCoordinator(
            sp.GetService<IShareDeliverySink>() ?? new RefusingShareDeliverySink(),
            sp.GetRequiredService<IRecoveryAlertSink>(),
            sp.GetService<IDeviceEnrolment>() ?? throw new InvalidOperationException("Device Enrolment is not installed."),
            sp.GetService<IOwnerDeviceRevoker>(),
            sp.GetService<IAlertPublisher>()));

        // No default relying party or origin: without both the routes answer 503.
        if (TryFido2Options(options) is { } fido)
        {
            services.TryAddSingleton(fido);
        }
    }

    private static OwnerRecoveryHttpOptions ReadOptions(IConfiguration configuration)
    {
        var section = configuration.GetSection(OwnerRecoveryHttpOptions.SectionName);
        var options = new OwnerRecoveryHttpOptions
        {
            RelyingPartyId = section["RelyingPartyId"] is { Length: > 0 } rp ? rp : configuration[BiometricNames.RelyingPartyIdKey],
            AllowedOrigins = section.GetSection("AllowedOrigins").GetChildren().Select(c => c.Value).OfType<string>().ToArray(),
        };
        if (int.TryParse(section["MaxRequestsPerMinutePerIp"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var perIp))
        {
            options.MaxRequestsPerMinutePerIp = perIp;
        }

        if (int.TryParse(section["MaxRequestsPerMinutePerMember"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var perMember))
        {
            options.MaxRequestsPerMinutePerMember = perMember;
        }

        if (int.TryParse(section["PendingChallengeMinutes"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes))
        {
            options.PendingChallengeMinutes = minutes;
        }

        return options;
    }

    private static Fido2Options? TryFido2Options(OwnerRecoveryHttpOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.RelyingPartyId) || options.AllowedOrigins.Length == 0)
        {
            return null;
        }

        try
        {
            return new Fido2Options(options.RelyingPartyId, options.AllowedOrigins);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}

/// <summary>Stands in for share delivery, which only the setup flow uses: the HTTP routes never hand out a share.</summary>
internal sealed class RefusingShareDeliverySink : IShareDeliverySink
{
    public Task DeliverAsync(string backupOwnerId, ReadOnlyMemory<byte> envelope, CancellationToken ct = default) =>
        throw new InvalidOperationException("Share delivery is not available over HTTP.");
}
