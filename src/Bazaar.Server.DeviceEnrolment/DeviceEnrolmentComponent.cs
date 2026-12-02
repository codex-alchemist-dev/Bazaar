using Bazaar.Server.Biometric;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.DeviceEnrolment;

/// <summary>
/// The owner device enrolment ceremony as a Bazaar Component (doc 32 section 5b). It registers the ceremony only when the relying-party
/// id is set, the same condition as the biometric verifier it needs. The two attestors stay the refusing defaults until a hardware
/// attestation verifier module is composed, so enrolment is refused rather than weakened.
/// </summary>
public sealed class DeviceEnrolmentComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "device-enrolment",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["biometric", "remote"],
        Provides: ["feature:device-enrolment"],
        Description: "Owner device enrolment ceremony that uses the biometric verifier; attestation stays refused until a hardware verifier is composed.",
        Tags: ["identity", "security"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        if (string.IsNullOrWhiteSpace(configuration[BiometricNames.RelyingPartyIdKey]))
        {
            return;
        }

        services.AddBazaarDeviceEnrolment();
    }
}
