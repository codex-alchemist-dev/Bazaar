using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Biometric;

/// <summary>
/// The biometric assertion verifier as a Bazaar Component (doc 48 section 8.1). It registers the verifier when the operator has set the
/// relying-party id (<see cref="BiometricNames.RelyingPartyIdKey"/>); without it nothing is registered, so every consumer fails closed.
/// The credential store comes from the Postgres provider (<c>device-enrolment-postgres</c>).
/// </summary>
public sealed class BiometricComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "biometric",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:biometric"],
        Description: "Biometric assertion verifier for the owner-signed gate. Registers nothing until the relying-party id is set, so consumers fail closed.",
        Tags: ["auth", "security"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        if (configuration[BiometricNames.RelyingPartyIdKey]?.Trim().ToLowerInvariant() is not { Length: > 0 } rpId)
        {
            return;
        }

        services.AddBazaarBiometric(new BiometricPolicy { RelyingPartyId = rpId });
    }
}
