using Bazaar.Server.SignIn.WebAuthn.Credentials;
using Bazaar.Server.SignIn.WebAuthn.Registration;
using Cdax.Identity.Passkeys;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.SignIn.WebAuthn;

/// <summary>Registers the Postgres credential store of the WebAuthn sign-in module (table <c>webauthn_credential</c>).</summary>
public static class SignInWebAuthnPostgresServiceCollectionExtensions
{
    /// <summary>Registers <see cref="PostgresPasskeyCredentialStore"/> as the Cdax <see cref="IPasskeyCredentialStore"/> and the owner-row bootstrap principal source. Needs an <c>NpgsqlDataSource</c> in the container.</summary>
    public static IServiceCollection AddBazaarSignInWebAuthnPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IPasskeyCredentialStore, PostgresPasskeyCredentialStore>();
        services.Replace(ServiceDescriptor.Singleton<IBootstrapPrincipalSource, OwnerRowBootstrapPrincipalSource>());
        return services;
    }
}
