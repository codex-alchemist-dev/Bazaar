using Bazaar.Server.ColumnSeal;
using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Security.Approvals.Db;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Security;

/// <summary>The Postgres store for the durable owner approvals (doc 15, "Approval flow"). Call it next to <c>AddBazaarOwnerApprovals</c>.</summary>
public static class OwnerApprovalsPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PostgresApprovalStore"/> as <see cref="IApprovalStore"/> over the shared <see cref="NpgsqlDataSource"/>.
    /// TryAdd, so a store registered first is kept.
    /// </summary>
    /// <remarks>
    /// The host must register the <see cref="NpgsqlDataSource"/> and the <see cref="IColumnSealer"/> (payload and target are sealed). Without a data source the store cannot be resolved, so the host fails
    /// closed. The neutral registration (<c>AddBazaarOwnerApprovals</c>) resolves this store lazily, so the order of the two calls does
    /// not matter.
    /// </remarks>
    public static IServiceCollection AddBazaarOwnerApprovalsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IApprovalStore>(sp => new PostgresApprovalStore(sp.GetRequiredService<NpgsqlDataSource>(), (IColumnSealer)sp.GetRequiredService(typeof(IColumnSealer))));
        services.TryAddSingleton<IGrantedApprovalReader>(sp => new PostgresApprovalStore(sp.GetRequiredService<NpgsqlDataSource>(), (IColumnSealer)sp.GetRequiredService(typeof(IColumnSealer))));
        return services;
    }
}
