using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Identity;
using Cdax.Identity.Passkeys;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.SignIn.Passkeys;

/// <summary>
/// Registers the neutral half of the WebAuthn passkey check for the sign-in page (doc 32 section 4): the relying-party settings and the
/// default enrolment caller. The verifier and the enrolment service come from a provider module (<c>Bazaar.Server.SignIn.Passkeys.Fido2</c>)
/// and the credential store from <c>.Postgres</c>. It needs <c>signin:rpId</c>; without
/// either it registers nothing and the deny-all default stays. It replaces only that default, so a verifier a host chose first
/// (the development one while dev auth is on) is kept.
/// </summary>
public sealed class PasskeysComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "sign-in-passkeys",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["sign-in"],
        Provides: ["feature:sign-in-passkeys"]);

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

        // With no host binding the caller refuses every token, so enrolment answers the generic refusal rather than 501 or a guess.
        services.TryAddSingleton<IEnrolmentCaller, RefusingEnrolmentCaller>();
    }
}

/// <summary>Default <see cref="IEnrolmentCaller"/>: refuses every token until the host binds a real one.</summary>
public sealed class RefusingEnrolmentCaller : IEnrolmentCaller
{
    /// <inheritdoc />
    public Task<EnrolmentPerson?> ResolveAsync(string bearerToken, CancellationToken cancellationToken = default) => Task.FromResult<EnrolmentPerson?>(null);
}
