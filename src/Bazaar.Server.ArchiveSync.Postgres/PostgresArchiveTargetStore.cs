using Cdax.Core;
using Npgsql;

namespace Bazaar.Server.ArchiveSync.Postgres;

/// <summary>
/// The Postgres <see cref="IArchiveTargetStore"/> over <c>archive_sync_target</c> (migration <c>archive_sync/0001_cursor.sql</c>, doc 76 section 9.4).
/// <see cref="SaveAsync"/> replaces the row whole, as the in-memory store does, so a caller that saves a state keeps the pause it read. Pause and
/// resume touch only the pause reason.
/// </summary>
public sealed class PostgresArchiveTargetStore(NpgsqlDataSource dataSource) : IArchiveTargetStore
{
    private const string _columns = "target_id, kind, enabled, paused_reason, last_ok_at";
    private const string _list = "SELECT " + _columns + " FROM archive_sync_target ORDER BY target_id COLLATE \"C\"";
    private const string _get = "SELECT " + _columns + " FROM archive_sync_target WHERE target_id = $1";
    private const string _save =
        "INSERT INTO archive_sync_target (target_id, kind, enabled, paused_reason, last_ok_at) VALUES ($1, $2, $3, $4, $5) " +
        "ON CONFLICT (target_id) DO UPDATE SET kind = EXCLUDED.kind, enabled = EXCLUDED.enabled, " +
        "paused_reason = EXCLUDED.paused_reason, last_ok_at = EXCLUDED.last_ok_at";
    private const string _pause = "UPDATE archive_sync_target SET paused_reason = $2 WHERE target_id = $1";
    private const string _resume = "UPDATE archive_sync_target SET paused_reason = NULL WHERE target_id = $1";

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ArchiveTargetState>> ListAsync(CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_list);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<ArchiveTargetState>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(Read(reader));
        }

        return list;
    }

    /// <inheritdoc />
    public async ValueTask<ArchiveTargetState?> GetAsync(string targetId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_get);
        cmd.Parameters.Add(Sql.P(targetId));
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? Read(reader) : null;
    }

    /// <inheritdoc />
    public async ValueTask SaveAsync(ArchiveTargetState state, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(state);
        await using var cmd = dataSource.CreateCommand(_save);
        cmd.Parameters.Add(Sql.P(state.TargetId));
        cmd.Parameters.Add(Sql.P(state.Kind));
        cmd.Parameters.Add(Sql.P(state.Enabled));
        cmd.Parameters.Add(Sql.P<string?>(state.PausedReason));
        cmd.Parameters.Add(Sql.P(state.LastOkAt));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask PauseAsync(string targetId, string reason, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_pause);
        cmd.Parameters.Add(Sql.P(targetId));
        cmd.Parameters.Add(Sql.P(reason));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask ResumeAsync(string targetId, Principal operatorPrincipal, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(operatorPrincipal);
        await using var cmd = dataSource.CreateCommand(_resume);
        cmd.Parameters.Add(Sql.P(targetId));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static ArchiveTargetState Read(NpgsqlDataReader r) => new(
        r.GetString(0), r.GetString(1), r.GetBoolean(2),
        r.IsDBNull(3) ? null : r.GetString(3),
        r.IsDBNull(4) ? null : r.GetFieldValue<DateTimeOffset>(4));
}
