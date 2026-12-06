using Bazaar.Server.WebAdmin;
using Cdax.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.SignIn.Postgres;

/// <summary>Registers the shared handoff-code store. Call it before the sign-in module adds its in-memory default, so the shared store wins.</summary>
public static class SignInPostgresServiceCollectionExtensions
{
    /// <summary>Registers <see cref="PostgresHandoffCodeStore"/> as <see cref="IHandoffCodeStore"/> (TryAdd). Needs an <c>NpgsqlDataSource</c> in the container.</summary>
    public static IServiceCollection AddBazaarSignInPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IHandoffCodeStore, PostgresHandoffCodeStore>();
        return services;
    }

    /// <summary>
    /// Registers <see cref="PostgresAdminSessionStore"/> as <see cref="IAdminSessionStore"/> (doc 51 Session). Replace, not TryAdd, so it wins over
    /// the panel component's in-memory default whichever is registered first. Needs an <c>NpgsqlDataSource</c>; the session options and the
    /// revocation check come from the container when the panel registered them, else the floors and no revocation.
    /// </summary>
    public static IServiceCollection AddBazaarAdminSessionsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IAdminSessionStore>(sp => new PostgresAdminSessionStore(
            sp.GetRequiredService<NpgsqlDataSource>(),
            sp.GetService<AdminSessionOptions>() ?? AdminSessionOptions.Default,
            sp.GetService<IAdminRevocationCheck>() ?? new NeverRevoked())));
        return services;
    }

    private sealed class NeverRevoked : IAdminRevocationCheck
    {
        public Task<bool> IsRevokedAsync(Guid principalId, Guid deviceId, CancellationToken ct = default) => Task.FromResult(false);
    }
}
