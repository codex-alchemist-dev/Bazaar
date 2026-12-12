using Bazaar.Degradation;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.SignIn.WebAuthn.Registration;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Identity;
using Cdax.Identity.Passkeys;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.SignIn.WebAuthn;

/// <summary>
/// Real passkey verification and registration for the sign-in page (docs/design/32 section 4, docs/design/51 section 5). It
/// replaces the sign-in module's deny-all verifier, owns the <c>sign_in_webauthn</c> migration namespace, and needs the audit log:
/// a passkey is never registered unrecorded. Operator settings are in <see cref="WebAuthnOptions"/>.
/// </summary>
public sealed class SignInWebAuthnComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "sign-in-webauthn",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["sign-in", "audit"],
        Provides: ["feature:sign-in-webauthn"],
        Description: "Real passkey verification and registration for the sign-in page.",
        SingleOwnerSeams: ["IPasskeyAssertionVerifier"],
        Tags: ["auth", "security"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddBazaarSignInWebAuthn(configuration);
    }
}

public static class SignInWebAuthnServiceCollectionExtensions
{
    /// <summary>
    /// Registers the verifier (replacing the sign-in module's deny-all one), the registration services and the bootstrap-code
    /// announcer. The caller must register an <see cref="IPasskeyCredentialStore"/> (the Postgres provider's
    /// <c>AddBazaarSignInWebAuthnPostgres</c>) and an <c>IAuditLog</c>.
    /// </summary>
    public static IServiceCollection AddBazaarSignInWebAuthn(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(WebAuthnOptions.Read(configuration));
        services.TryAddSingleton<AttestationVerifier>();
        services.TryAddSingleton<RegistrationChallengeStore>();
        services.TryAddSingleton<BootstrapCodeService>();
        services.TryAddSingleton<IRegistrationPrincipalResolver, NoSignedInPrincipalResolver>();
        services.TryAddSingleton<IRegistrationPrincipalDirectory, AnyRegistrationPrincipalDirectory>();
        services.TryAddSingleton<IBootstrapCodeSink, ConsoleBootstrapCodeSink>();
        services.TryAddSingleton<IBootstrapPrincipalSource, ConfiguredBootstrapPrincipalSource>();

        // Replace, not TryAdd: the sign-in module registers its deny-all verifier first, and this component depends on it.
        services.Replace(ServiceDescriptor.Singleton<IPasskeyAssertionVerifier, WebAuthnAssertionVerifier>());
        services.AddHostedServiceOrIdle(
            "sign-in-webauthn",
            "bootstrap-announce",
            [typeof(IPasskeyCredentialStore)],
            sp => ActivatorUtilities.CreateInstance<BootstrapCodeAnnouncer>(sp));
        return services;
    }
}
