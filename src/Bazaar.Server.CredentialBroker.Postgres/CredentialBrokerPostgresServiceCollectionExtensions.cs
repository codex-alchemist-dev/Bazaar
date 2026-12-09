using Bazaar.Server.ColumnSeal;
using Bazaar.Server.CredentialBroker.Rotation;
using Bazaar.Server.Security.Audit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.CredentialBroker.Postgres;

/// <summary>Registers the durable credential broker stores.</summary>
public static class CredentialBrokerPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Postgres revocation store, rotation state store, rotation candidate log and grant source (TryAdd) when an <c>NpgsqlDataSource</c> is
    /// registered. With none this registers nothing, so the broker's unavailable stand-ins stay and every lease is refused (fail closed).
    /// The revocation store, the candidate log and the grant store seal the revocation reason, candidate notes and repository lists, so the host must also register the <see cref="IColumnSealer"/> (resolved lazily; without one the stores cannot be built and every lease is refused).
    /// Call it before <c>AddBazaarCredentialBroker</c>. The grant writer (<see cref="IAgentGrantAdmin"/>) is and the grant source are registered only when an
    /// <see cref="ITransactionalAuditLog"/> is also present (otherwise nobody has a grant), and only the owner-approved grant route (Bazaar.Server.CredentialBroker.Grants) uses the writer.
    /// </summary>
    public static IServiceCollection AddBazaarCredentialBrokerPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!services.Any(d => d.ServiceType == typeof(NpgsqlDataSource)))
        {
            return services;
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IBrokerRevocationStore>(sp =>
            new PostgresBrokerRevocationStore(sp.GetRequiredService<NpgsqlDataSource>(), sp.GetRequiredService<IColumnSealer>(), sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IRotationStateStore>(sp => new PostgresRotationStateStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IRotationCandidateLog>(sp =>
            new PostgresRotationCandidateLog(
                sp.GetRequiredService<NpgsqlDataSource>(), sp.GetRequiredService<TimeProvider>(), (IColumnSealer)sp.GetRequiredService(typeof(IColumnSealer))));

        if (services.Any(d => d.ServiceType == typeof(ITransactionalAuditLog)))
        {
            services.TryAddSingleton(sp => new PostgresAgentGrantStore(
                sp.GetRequiredService<NpgsqlDataSource>(), sp.GetRequiredService<ITransactionalAuditLog>(),
                (IColumnSealer)sp.GetRequiredService(typeof(IColumnSealer)), sp.GetRequiredService<TimeProvider>()));
            services.TryAddSingleton<IAgentGrantSource>(sp => sp.GetRequiredService<PostgresAgentGrantStore>());
            services.TryAddSingleton<IAgentGrantAdmin>(sp => sp.GetRequiredService<PostgresAgentGrantStore>());
        }

        return services;
    }
}
