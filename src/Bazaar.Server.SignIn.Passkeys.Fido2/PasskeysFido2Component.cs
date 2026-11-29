using Bazaar.Server.SignIn.Handoff;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Identity;
using Cdax.Identity.Passkeys;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.SignIn.Passkeys;

/// <summary>
/// The <c>Fido2</c> provider of the passkey sign-in module (doc 32 section 4): registers the assertion verifier and the enrolment
/// service. With no <c>signin:rpId</c> it registers nothing and the deny-all default stays. It replaces only that default, so a
/// verifier a host chose first (the development one while dev auth is on) is kept. The credential store is a separate provider.
/// </summary>
public sealed class PasskeysFido2Component : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "sign-in-passkeys-fido2",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["sign-in", "sign-in-passkeys"],
        Provides: ["feature:sign-in-passkeys-fido2"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        if (PasskeyOptions.Read(configuration) is not { } options)
        {
            return;
        }

        services.TryAddSingleton(options);
        services.TryAddSingleton<IPasskeyEnrolment>(sp => new PasskeyEnrolmentService(
            sp.GetRequiredService<IPasskeyCredentialStore>(),
            sp.GetRequiredService<IEnrolmentCaller>(),
            sp.GetRequiredService<PasskeyOptions>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System,
            sp.GetService<Bazaar.Server.Security.Audit.IAuditLog>()));

        var existing = services.LastOrDefault(d => d.ServiceType == typeof(IPasskeyAssertionVerifier));
        if (existing is null || existing.ImplementationType == typeof(DenyAllPasskeyVerifier))
        {
            services.Replace(ServiceDescriptor.Singleton<IPasskeyAssertionVerifier>(sp =>
                new PasskeyAssertionVerifier(sp.GetRequiredService<IPasskeyCredentialStore>(), sp.GetRequiredService<PasskeyOptions>())));
        }
    }
}
