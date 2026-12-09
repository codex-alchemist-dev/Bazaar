using System.Data.Common;
using Bazaar.Server.Identity.Kek.Postgres;
using Bazaar.Server.Security.Audit.Db;
using Npgsql;

namespace Bazaar.Server.Identity.Kek.Rewrap;

/// <summary>
/// The Postgres stores and audit sink of <c>kek rewrap</c> (doc 14), built over the host's shared data source. They live here so the host
/// start-up code names no <c>Npgsql</c> type (BAZAAR-COMPONENTS section 3.4, PROPOSED; doc 04 rule 1).
/// </summary>
public static class KekRewrapPostgresStores
{
    /// <summary>Builds the Guid-keyed stores, the text-keyed stores and the audit sink over <paramref name="dataSource"/>.</summary>
    public static KekRewrapStoreSet Create(DbDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        var npgsql = (NpgsqlDataSource)dataSource;
        return new KekRewrapStoreSet(
            [new PostgresKekRewrapStore(npgsql), new PostgresSoulDekRewrapStore(npgsql)],
            [new Bazaar.Server.Secrets.Postgres.PostgresSecretScopeKeyRewrapStore(npgsql)],
            new AuditLogKekSink(new PostgresAuditLog(npgsql), "kek-rewrap"));
    }
}

/// <summary>The stores and the audit sink one re-wrap pass runs over.</summary>
public sealed record KekRewrapStoreSet(
    IReadOnlyList<IKekRewrapStore> Stores,
    IReadOnlyList<IKekKeyedRewrapStore> KeyedStores,
    IKekAuditSink Audit);
