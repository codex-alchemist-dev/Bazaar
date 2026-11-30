using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.CodingPermissions.Postgres;

/// <summary>Registration for the Postgres provider of the coding permissions (the push approval candidate query).</summary>
public static class CodingPermissionsPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Binds <see cref="IApprovedPushApprovalIds"/> to the <c>approval</c> table over the shared <see cref="NpgsqlDataSource"/>. The data
    /// source is resolved when the candidates are first needed, so registration order does not matter; with no data source the
    /// candidates are empty, which keeps a push at "needs approval". TryAdd: a registration made first wins.
    /// </summary>
    public static IServiceCollection AddBazaarCodingPermissionsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IApprovedPushApprovalIds>(sp => sp.GetService<NpgsqlDataSource>() is { } data
            ? new PostgresApprovedPushApprovalIds(data)
            : NoApprovedPushApprovalIds.Instance);
        return services;
    }
}
