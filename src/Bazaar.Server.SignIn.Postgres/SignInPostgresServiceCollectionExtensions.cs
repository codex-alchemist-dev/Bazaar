using Bazaar.Server.WebAdmin;
using Bazaar.Degradation;
using Cdax.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.SignIn.Postgres;

/// <summary>Registers the shared handoff-code store. It replaces the sign-in module's refusing default, whichever registers first.</summary>
public static class SignInPostgresServiceCollectionExtensions
{
    /// <summary>Registers <see cref="PostgresHandoffCodeStore"/> as <see cref="IHandoffCodeStore"/> (Replace). With no <c>NpgsqlDataSource</c> the refusing stand-in stays and health names the missing database.</summary>
    public static IServiceCollection AddBazaarSignInPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IHandoffCodeStore>(sp =>
            sp.GetService<NpgsqlDataSource>() is { } dataSource
                ? new PostgresHandoffCodeStore(dataSource)
                : new UnavailableHandoffCodeStore(DatabaseDegradation.Report(sp, "sign-in", "handoff-codes", "Sign-in Postgres"))));
        return services;
    }

    /// <summary>
    /// Registers <see cref="PostgresAdminSessionStore"/> as <see cref="IAdminSessionStore"/> (doc 51 Session). Replace, not TryAdd, so it wins over
    /// the panel component's refusing default whichever is registered first. With no <c>NpgsqlDataSource</c> the stand-in refuses every session; otherwise the session options and the
    /// revocation check come from the container when the panel registered them, else the floors and no revocation.
    /// </summary>
    public static IServiceCollection AddBazaarAdminSessionsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IAdminSessionStore>(sp =>
            sp.GetService<NpgsqlDataSource>() is { } dataSource
                ? new PostgresAdminSessionStore(
                    dataSource,
                    sp.GetService<AdminSessionOptions>() ?? AdminSessionOptions.Default,
                    sp.GetService<IAdminRevocationCheck>() ?? new NeverRevoked())
                : new NoDatabaseAdminSessionStore(DatabaseDegradation.Report(sp, "web-admin", "admin-sessions", "Sign-in Postgres"))));
        return services;
    }

    private sealed class NeverRevoked : IAdminRevocationCheck
    {
        public Task<bool> IsRevokedAsync(Guid principalId, Guid deviceId, CancellationToken ct = default) => Task.FromResult(false);
    }

    // Same refusal as Bazaar.Server.WebAdmin's default stand-in; this provider references only the panel's abstractions.
    private sealed class NoDatabaseAdminSessionStore(DegradedPart part) : IAdminSessionStore
    {
        public Task<CreatedPanelSession> CreateAsync(AdminIdentity identity, DateTimeOffset now, CancellationToken ct = default) =>
            Task.FromException<CreatedPanelSession>(new PartUnavailableException(part));

        public Task<PanelSession?> ValidateAsync(string cookieValue, DateTimeOffset now, CancellationToken ct = default) => Task.FromResult<PanelSession?>(null);

        public Task RevokeAsync(string sessionId, CancellationToken ct = default) => Task.CompletedTask;
    }
}
