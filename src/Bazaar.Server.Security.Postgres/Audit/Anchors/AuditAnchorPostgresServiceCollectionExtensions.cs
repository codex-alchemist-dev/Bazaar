using Bazaar.Degradation;
using Bazaar.Server.Security.Audit.Db;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Security.Audit.Anchors;

/// <summary>The Postgres stores for audit anchoring (doc 48, section 5.3). Call it next to <c>AddAuditAnchoring</c>.</summary>
public static class AuditAnchorPostgresServiceCollectionExtensions
{
    /// <summary>
    /// When the <c>AuditAnchor</c> section enables anchoring, registers <see cref="PostgresAuditAnchorStore"/> as
    /// <see cref="IAuditAnchorStore"/>, <see cref="PostgresAuditAnchorFailureLog"/> as <see cref="IAuditAnchorFailureLog"/> and
    /// <see cref="PostgresAuditAnchorAtomicWriter"/> as <see cref="IAuditAnchorAtomicWriter"/>. When anchoring is off, registers nothing,
    /// the same as <c>AddAuditAnchoring</c>.
    /// </summary>
    /// <remarks>
    /// Needs <see cref="NpgsqlDataSource"/> and a transactional <see cref="ITransactionalAuditLog"/> (the Postgres audit log) at resolve
    /// time. Options are validated by <c>AddAuditAnchoring</c>, which must be called too.
    /// </remarks>
    public static IServiceCollection AddAuditAnchoringPostgres(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var enabled = configuration.GetSection(AuditAnchorOptions.SectionName).Get<AuditAnchorOptions>()?.Enabled ?? false;
        if (!enabled)
        {
            return services;
        }

        services.TryAddSingleton<IAuditAnchorStore>(sp => sp.GetRequiredService<PostgresAuditAnchorStore>());
        services.TryAddSingleton<IAuditAnchorFailureLog>(sp => sp.GetRequiredService<PostgresAuditAnchorFailureLog>());
        services.TryAddSingleton<PostgresAuditAnchorStore>();
        services.TryAddSingleton<PostgresAuditAnchorFailureLog>();
        // The atomic writer needs the transactional audit log (the audit module). Without it, a checkpoint cannot be anchored.
        services.TryAddSingletonOrUnavailable<IAuditAnchorAtomicWriter>(
            "security",
            "audit-anchor",
            [typeof(IAuditLog)],
            sp => new PostgresAuditAnchorAtomicWriter(
                sp.GetRequiredService<NpgsqlDataSource>(),
                sp.GetRequiredService<IAuditLog>() as ITransactionalAuditLog
                    ?? throw new InvalidOperationException("Audit anchoring needs a transactional audit log (ITransactionalAuditLog).")),
            part => new UnavailableAuditAnchorAtomicWriter(part));
        return services;
    }

    /// <summary>The atomic writer when the audit log is not installed: every scope fails with <see cref="PartUnavailableException"/>.</summary>
    private sealed class UnavailableAuditAnchorAtomicWriter(DegradedPart part) : IAuditAnchorAtomicWriter
    {
        public Task<IAuditAnchorAtomicScope> BeginAsync(CancellationToken ct = default) =>
            Task.FromException<IAuditAnchorAtomicScope>(new PartUnavailableException(part));
    }
}
