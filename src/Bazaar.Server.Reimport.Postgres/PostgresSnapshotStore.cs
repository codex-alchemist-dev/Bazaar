using Cdax.Core;
using Npgsql;
using static Bazaar.Server.Reimport.Postgres.FieldJson;

namespace Bazaar.Server.Reimport.Postgres;

/// <summary>
/// The Postgres <see cref="ISnapshotStore"/> over <c>reimport_snapshot</c> and <c>reimport_snapshot_item</c> (migration
/// <c>reimport/0001_snapshot.sql</c>, doc 76 section 6.3). A snapshot and its items commit in one transaction. A snapshot is the base a
/// hand-edited file cannot forge, so it is write-once: recording an id that exists, or a token that is already bound, is refused and
/// nothing is written.
/// </summary>
public sealed class PostgresSnapshotStore(NpgsqlDataSource dataSource) : ISnapshotStore
{
    private const string _insertSnapshot =
        "INSERT INTO reimport_snapshot (snapshot_id, token_id, source_kind, source_ref, created_at, created_by, expires_at) " +
        "VALUES ($1, $2, $3, $4, $5, $6, $7)";
    private const string _insertItem =
        "INSERT INTO reimport_snapshot_item (snapshot_id, target_kind, target_id, target_ver, fields) VALUES ($1, $2, $3, $4, $5::jsonb)";
    private const string _byToken =
        "SELECT snapshot_id, token_id, source_kind, source_ref, created_at, created_by, expires_at FROM reimport_snapshot WHERE token_id = $1";
    private const string _items =
        "SELECT target_kind, target_id, target_ver, fields::text FROM reimport_snapshot_item WHERE snapshot_id = $1 " +
        "ORDER BY target_kind COLLATE \"C\", target_id COLLATE \"C\"";

    /// <inheritdoc />
    public async ValueTask PutAsync(ReimportSnapshot snapshot, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (var cmd = new NpgsqlCommand(_insertSnapshot, conn, tx))
        {
            cmd.Parameters.Add(P(snapshot.SnapshotId));
            cmd.Parameters.Add(P<Guid?>(snapshot.TokenId));
            cmd.Parameters.Add(P(snapshot.SourceKind));
            cmd.Parameters.Add(P(snapshot.SourceRef));
            cmd.Parameters.Add(P(snapshot.CreatedAt));
            cmd.Parameters.Add(P(snapshot.CreatedBy.ToString()));
            cmd.Parameters.Add(P(snapshot.ExpiresAt));
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        foreach (var item in snapshot.Items)
        {
            await using var cmd = new NpgsqlCommand(_insertItem, conn, tx);
            cmd.Parameters.Add(P(snapshot.SnapshotId));
            cmd.Parameters.Add(P(item.TargetKind));
            cmd.Parameters.Add(P(item.TargetId));
            cmd.Parameters.Add(P(item.TargetVersion));
            cmd.Parameters.Add(P(Write(item.Fields)));
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<ReimportSnapshot?> GetByTokenAsync(Guid tokenId, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        Guid snapshotId;
        string kind;
        string reference;
        DateTimeOffset createdAt;
        string createdBy;
        DateTimeOffset? expiresAt;
        await using (var cmd = new NpgsqlCommand(_byToken, conn))
        {
            cmd.Parameters.Add(P(tokenId));
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return null;
            }

            snapshotId = reader.GetGuid(0);
            kind = reader.GetString(2);
            reference = reader.GetString(3);
            createdAt = reader.GetFieldValue<DateTimeOffset>(4);
            createdBy = reader.GetString(5);
            expiresAt = reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6);
        }

        var items = new List<SnapshotItem>();
        await using (var cmd = new NpgsqlCommand(_items, conn))
        {
            cmd.Parameters.Add(P(snapshotId));
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                items.Add(new SnapshotItem(reader.GetString(0), reader.GetString(1), reader.GetString(2), Read(reader.GetString(3))));
            }
        }

        return new ReimportSnapshot(snapshotId, tokenId, kind, reference, createdAt, Principal.Parse(createdBy), expiresAt, items);
    }
}
