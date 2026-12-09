using System.Data.Common;
using Bazaar.Server.ColumnSeal.Postgres;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.Audit.Db;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Bazaar.Server.ColumnSeal.Backfill;

/// <summary>
/// What the command works with: the privileged data source, a sealer over the KEK and the <c>column_dek</c> store, the audit log and the
/// registry. <see cref="Create"/> builds them from the pieces the host's <c>storage</c> subcommand already holds. Disposing it clears the
/// cached data keys; the data source and the KEK stay the caller's.
/// </summary>
public sealed class SealBackfillServices : IDisposable
{
    private readonly IDisposable? _keys;

    /// <summary>Creates the services around parts the caller built (tests pass their own sealer and audit log).</summary>
    public SealBackfillServices(NpgsqlDataSource privileged, IColumnSealer sealer, IAuditLog audit, ColumnBackfillRegistry registry, IDisposable? keys = null)
    {
        Privileged = privileged ?? throw new ArgumentNullException(nameof(privileged));
        Sealer = sealer ?? throw new ArgumentNullException(nameof(sealer));
        Audit = audit ?? throw new ArgumentNullException(nameof(audit));
        Registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _keys = keys;
    }

    /// <summary>The connection that may UPDATE and ALTER the tables (the migrator role; never the runtime role).</summary>
    public NpgsqlDataSource Privileged { get; }

    /// <summary>Seals under the same contexts the runtime writers use.</summary>
    public IColumnSealer Sealer { get; }

    /// <summary>Where the run's audit entries go: the same log the host writes to, appended offline over <see cref="Privileged"/>.</summary>
    public IAuditLog Audit { get; }

    /// <summary>The tables the feature modules contributed.</summary>
    public ColumnBackfillRegistry Registry { get; }

    /// <summary>Builds the sealer from <paramref name="kek"/> and the <c>column_dek</c> store in the database, and the audit log over the same data source.</summary>
    public static SealBackfillServices Create(
        DbDataSource privileged, IKekProvider kek, IConfiguration configuration, IEnumerable<IColumnBackfillContributor> contributors)
    {
        ArgumentNullException.ThrowIfNull(privileged);
        var npgsql = (NpgsqlDataSource)privileged;
        ArgumentNullException.ThrowIfNull(kek);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(contributors);
        var store = new PostgresColumnDekStore(npgsql, kek, ColumnSealComponent.ReadOptions(configuration));
        return new SealBackfillServices(npgsql, new ColumnSealer(store), new PostgresAuditLog(npgsql), new ColumnBackfillRegistry(contributors), store);
    }

    /// <inheritdoc />
    public void Dispose() => _keys?.Dispose();
}
