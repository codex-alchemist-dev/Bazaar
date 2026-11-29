using Cdax.Identity.Passkeys;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.SignIn.Passkeys;

/// <summary>Registers the Postgres credential store of the passkey sign-in module (table <c>passkey_credential</c>).</summary>
public static class SignInPasskeysPostgresServiceCollectionExtensions
{
    /// <summary>Registers <see cref="PostgresPasskeyCredentialStore"/> as the <see cref="IPasskeyCredentialStore"/> (TryAdd). Needs an <c>NpgsqlDataSource</c> in the container.</summary>
    public static IServiceCollection AddBazaarSignInPasskeysPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IPasskeyCredentialStore>(sp => new PostgresPasskeyCredentialStore(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}
