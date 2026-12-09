using System.Data.Common;
using Bazaar.Server.Identity.Kek.Postgres;
using Bazaar.Server.SealedStorage;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.Audit.Db;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Bazaar.Server.Identity.Kek.Rewrap;

/// <summary>
/// The Postgres stores and audit sink of <c>kek rewrap</c> (doc 14), built over the host's shared data source. They live here so the host
/// start-up code names no <c>Npgsql</c> type (BAZAAR-COMPONENTS section 3.4, PROPOSED; doc 04 rule 1).
/// </summary>
public static class KekRewrapPostgresStores
{
    /// <summary>Builds the Guid-keyed stores, the text-keyed stores and the audit sink over <paramref name="dataSource"/>.</summary>
    public static KekRewrapStoreSet Create(DbDataSource dataSource, IKekProvider source, IKekProvider target, string dataRoot)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        var npgsql = (NpgsqlDataSource)dataSource;
        var auditLog = new PostgresAuditLog(npgsql);
        List<IKekKeyedRewrapStore> keyedStores = [new Bazaar.Server.Secrets.Postgres.PostgresSecretScopeKeyRewrapStore(npgsql)];
        var sealedRoot = Path.Combine(dataRoot, "sealed");
        if (Directory.Exists(sealedRoot))
        {
            // Sealed scopes (doc 61 WP9): every scope's key header moves with the rest; their data files are not touched.
            var sealAudit = new HostSealAuditSink(
                new ServiceCollection().AddSingleton<IAuditLog>(auditLog).BuildServiceProvider(),
                NullLogger<HostSealAuditSink>.Instance);
            keyedStores.Add(new SealedScopeRewrapStore(sealedRoot, source, target, new FileSealAnchor(Path.Combine(dataRoot, "sealed-anchor")), sealAudit));
        }

        return new KekRewrapStoreSet(
            [new PostgresKekRewrapStore(npgsql), new PostgresSoulDekRewrapStore(npgsql)],
            keyedStores,
            new AuditLogKekSink(auditLog, "kek-rewrap"));
    }
}

/// <summary>The stores and the audit sink one re-wrap pass runs over.</summary>
public sealed record KekRewrapStoreSet(
    IReadOnlyList<IKekRewrapStore> Stores,
    IReadOnlyList<IKekKeyedRewrapStore> KeyedStores,
    IKekAuditSink Audit);
