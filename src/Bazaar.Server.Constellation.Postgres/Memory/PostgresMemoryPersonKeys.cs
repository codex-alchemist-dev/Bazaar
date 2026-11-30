using System.Security.Cryptography;
using Bazaar.Server.Constellation.Memory.Personal;
using Bazaar.Server.Identity.Kek;
using Npgsql;

namespace Bazaar.Server.Constellation.Postgres.Memory;

/// <summary>
/// The per-person key table for memory personal blocks (docs/design/08-memory-system.md section 9, doc 04, C01). It reads and writes
/// <c>person_key</c> with the same rows and the same KEK wrap as the GC bodies (key id as associated data), so erasing a person's
/// keys makes their memory spans unreadable too. Nothing is cached; it fails closed without a KEK.
/// </summary>
public sealed class PostgresMemoryPersonKeys(NpgsqlDataSource dataSource, IKekProvider kek) : IMemoryPersonKeys
{
    private const string _lockSql = "SELECT pg_advisory_xact_lock(hashtextextended($1::text, 0))";
    private const string _activeSql = """
        SELECT key_id, wrapped_key FROM person_key
        WHERE person_id = $1 AND destroyed_at IS NULL
        ORDER BY created_at DESC, key_id DESC LIMIT 1
        """;
    private const string _insertSql = "INSERT INTO person_key (key_id, person_id, wrapped_key) VALUES ($1, $2, $3)";
    private const string _keySql = "SELECT wrapped_key FROM person_key WHERE key_id = $1 AND destroyed_at IS NULL";

    /// <inheritdoc />
    public async ValueTask<(Guid KeyId, byte[] Key)> GetOrCreateActiveAsync(Guid subject, CancellationToken cancellationToken)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await using (var lockCmd = new NpgsqlCommand(_lockSql, conn, tx))
        {
            lockCmd.Parameters.AddWithValue(subject.ToString("D"));
            await lockCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var find = new NpgsqlCommand(_activeSql, conn, tx))
        {
            find.Parameters.AddWithValue(subject);
            await using var reader = await find.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var existingId = reader.GetGuid(0);
                var wrapped = reader.GetFieldValue<byte[]>(1);
                await reader.CloseAsync().ConfigureAwait(false);
                var existing = await kek.UnwrapAsync(kek.KekId, wrapped, existingId.ToByteArray(), cancellationToken).ConfigureAwait(false);
                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                return (existingId, existing);
            }
        }

        var keyId = Guid.CreateVersion7();
        var dataKey = RandomNumberGenerator.GetBytes(32);
        var newWrapped = await kek.WrapAsync(dataKey, keyId.ToByteArray(), cancellationToken).ConfigureAwait(false);
        await using (var insert = new NpgsqlCommand(_insertSql, conn, tx))
        {
            insert.Parameters.AddWithValue(keyId);
            insert.Parameters.AddWithValue(subject);
            insert.Parameters.AddWithValue(newWrapped);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return (keyId, dataKey);
    }

    /// <inheritdoc />
    public async ValueTask<byte[]?> GetAsync(Guid keyId, CancellationToken cancellationToken)
    {
        await using var cmd = dataSource.CreateCommand(_keySql);
        cmd.Parameters.AddWithValue(keyId);
        if (await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not byte[] wrapped)
            return null;
        return await kek.UnwrapAsync(kek.KekId, wrapped, keyId.ToByteArray(), cancellationToken).ConfigureAwait(false);
    }
}
