using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.OwnerRecovery.Postgres;

/// <summary>Registers the durable owner recovery stores.</summary>
public static class OwnerRecoveryPostgresRegistration
{
    /// <summary>
    /// Registers the Postgres stores and the device revoker. Needs an <c>NpgsqlDataSource</c> in the container, supplied by the host, so a
    /// missing one fails at first resolve instead of falling back to a weaker store.
    /// </summary>
    public static IServiceCollection AddBazaarOwnerRecoveryPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IRecoveryCaseStore, PostgresRecoveryCaseStore>();
        services.TryAddSingleton<IRecoveryMemberStore, PostgresRecoveryMemberStore>();
        services.TryAddSingleton<IOwnerDeviceRevoker, PostgresOwnerDeviceRevoker>();
        return services;
    }
}
