using Bazaar.Server.Identity.Signing;
using Npgsql;

namespace Bazaar.Server.Identity.Postgres;

/// <summary>One index row: a signing key's id, KEK id and timings. The key bytes are in the secret store, never here.</summary>
public sealed record SigningKeyIndexRow(Guid DekId, string Scope, string KekId, DateTimeOffset CreatedAt, DateTimeOffset? RetiredAt);

/// <summary>Which signing keys exist and which is live (table <c>identity_signing_key</c>).</summary>
public interface ISigningKeyIndex
{
    /// <summary>The live row of the scope, or null.</summary>
    ValueTask<SigningKeyIndexRow?> GetLiveAsync(string scope, CancellationToken cancellationToken);

    /// <summary>Every row of the scope, oldest first.</summary>
    ValueTask<IReadOnlyList<SigningKeyIndexRow>> ListAsync(string scope, CancellationToken cancellationToken);

    /// <summary>Retires the live row at <paramref name="retiredAt"/> and inserts the new live one, in one transaction. False when the one-live rule was lost to another host (nothing changed).</summary>
    ValueTask<bool> TryRotateAsync(NewSigningKey newKey, DateTimeOffset retiredAt, CancellationToken cancellationToken);

    /// <summary>Inserts a row copied from the legacy table. A row for the id that already exists is left as it is. When the scope already has a live row and this one is live, it is inserted as retired at <paramref name="now"/>.</summary>
    ValueTask InsertCopiedAsync(SigningKeyIndexRow row, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Marks retired rows that retired on or before the cutoff as cleared and returns their ids, so the caller can delete the key secrets.</summary>
    ValueTask<IReadOnlyList<Guid>> ClearRetiredAsync(string scope, DateTimeOffset retiredOnOrBefore, DateTimeOffset clearedAt, CancellationToken cancellationToken);
}

/// <summary>Postgres implementation of <see cref="ISigningKeyIndex"/>.</summary>
public sealed class PostgresSigningKeyIndex(NpgsqlDataSource dataSource) : ISigningKeyIndex
{
    private const string _columns = "dek_id, scope, kek_id, created_at, retired_at";

    /// <inheritdoc />
    public async ValueTask<SigningKeyIndexRow?> GetLiveAsync(string scope, CancellationToken cancellationToken)
    {
        await using var cmd = dataSource.CreateCommand($"SELECT {_columns} FROM identity_signing_key WHERE scope = $1 AND retired_at IS NULL");
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = scope });
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Read(reader) : null;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<SigningKeyIndexRow>> ListAsync(string scope, CancellationToken cancellationToken)
    {
        await using var cmd = dataSource.CreateCommand($"SELECT {_columns} FROM identity_signing_key WHERE scope = $1 ORDER BY created_at");
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = scope });
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var rows = new List<SigningKeyIndexRow>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(Read(reader));
        }

        return rows;
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryRotateAsync(NewSigningKey newKey, DateTimeOffset retiredAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(newKey);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using (var retire = new NpgsqlCommand("UPDATE identity_signing_key SET retired_at = $2 WHERE scope = $1 AND retired_at IS NULL", connection))
            {
                retire.Transaction = tx;
                retire.Parameters.Add(new NpgsqlParameter<string> { TypedValue = newKey.Scope });
                retire.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = retiredAt });
                await retire.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var insert = new NpgsqlCommand("INSERT INTO identity_signing_key (dek_id, scope, kek_id, created_at) VALUES ($1, $2, $3, $4)", connection))
            {
                insert.Transaction = tx;
                insert.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = newKey.DekId });
                insert.Parameters.Add(new NpgsqlParameter<string> { TypedValue = newKey.Scope });
                insert.Parameters.Add(new NpgsqlParameter<string> { TypedValue = newKey.KekId });
                insert.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = newKey.CreatedAt });
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public async ValueTask InsertCopiedAsync(SigningKeyIndexRow row, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(row);
        // A copied live row never displaces a live row that already exists: it is kept, as retired now.
        await using var cmd = dataSource.CreateCommand(
            "INSERT INTO identity_signing_key (dek_id, scope, kek_id, created_at, retired_at) " +
            "SELECT $1, $2, $3, $4, CASE WHEN $5::timestamptz IS NULL AND EXISTS (SELECT 1 FROM identity_signing_key WHERE scope = $2 AND retired_at IS NULL) THEN $6 ELSE $5 END " +
            "ON CONFLICT (dek_id) DO NOTHING");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = row.DekId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = row.Scope });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = row.KekId });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = row.CreatedAt });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset?> { TypedValue = row.RetiredAt, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.TimestampTz });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Guid>> ClearRetiredAsync(string scope, DateTimeOffset retiredOnOrBefore, DateTimeOffset clearedAt, CancellationToken cancellationToken)
    {
        await using var cmd = dataSource.CreateCommand(
            "UPDATE identity_signing_key SET key_cleared_at = $3 WHERE scope = $1 AND retired_at IS NOT NULL AND retired_at <= $2 AND key_cleared_at IS NULL RETURNING dek_id");
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = scope });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = retiredOnOrBefore });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = clearedAt });
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var ids = new List<Guid>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids;
    }

    private static SigningKeyIndexRow Read(NpgsqlDataReader reader) =>
        new(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetFieldValue<DateTimeOffset>(3),
            reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4));
}
