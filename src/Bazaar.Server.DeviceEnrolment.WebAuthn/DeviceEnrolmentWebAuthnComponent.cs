using Bazaar.Server.Modules.Health;
using Bazaar.Server.SignIn.WebAuthn;
using Bazaar.Server.SignIn.WebAuthn.Registration;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.DeviceEnrolment.WebAuthn;

/// <summary>
/// Registers the WebAuthn credential attestor for owner device enrolment (doc 32 section 5b). It replaces the refusing default only
/// when the relying party and origins are configured; otherwise the refusing default stays and enrolment is refused (fail closed).
/// The approval-key attestor is not part of this module and stays refusing.
/// </summary>
public sealed class DeviceEnrolmentWebAuthnComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "device-enrolment-webauthn",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["device-enrolment", "sign-in-webauthn"],
        Provides: ["feature:device-enrolment-credential-attestor"],
        Description: "WebAuthn registration verifier (attestation none, ES256) for the enrolment credential; the credential enrols unattested.",
        Tags: ["identity", "security"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        var options = WebAuthnOptions.Read(configuration);
        if (!options.IsConfigured)
        {
            return;
        }

        services.RemoveAll<ICredentialAttestor>();
        services.AddSingleton<ICredentialAttestor>(new WebAuthnCredentialAttestor(new AttestationVerifier(options)));
    }
}
