using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Npgsql;

namespace Bazaar.Server.ColumnSeal.Postgres;

/// <summary>
/// Describes one plain column that is being sealed (doc 63 section 9, steps 2 and 3): the table, its bigint key, the plain column and the
/// three sealed columns that sit beside it. <see cref="ExtraSelects"/> are SQL expressions (code constants, never input) whose text values
/// <see cref="ContextFor"/> needs to rebuild the same <see cref="ColumnSealContext"/> the writer uses.
/// </summary>
public sealed record ColumnBackfillSpec(
    string Table,
    string KeyColumn,
    string PlainColumn,
    string CiphertextColumn,
    string NonceColumn,
    string KeyIdColumn,
    IReadOnlyList<string> ExtraSelects,
    Func<long, IReadOnlyList<string?>, ColumnSealContext> ContextFor);

/// <summary>
/// The same as <see cref="ColumnBackfillSpec"/> for a table whose key is several columns (for example <c>soul_versions (soul_id, version)</c>).
/// <see cref="ContextFor"/> receives each key column's value as invariant text, in <see cref="KeyColumns"/> order.
/// </summary>
public sealed record CompositeColumnBackfillSpec(
    string Table,
    IReadOnlyList<string> KeyColumns,
    string PlainColumn,
    string CiphertextColumn,
    string NonceColumn,
    string KeyIdColumn,
    IReadOnlyList<string> ExtraSelects,
    Func<IReadOnlyList<string>, IReadOnlyList<string?>, ColumnSealContext> ContextFor);

/// <summary>
/// Seals the rows of a column that were written before its seal migration. Resumable and idempotent: each batch takes the next rows by key
/// that still have plain text and no ciphertext, so a stopped run continues where it left off and a finished run does nothing. It must run
/// on a connection that may UPDATE the table (the owner role the migrations use), because the runtime role of an append-only table cannot.
/// The plain column is set to NULL in the same statement that stores the ciphertext, so a row never holds both.
/// </summary>
public static partial class ColumnBackfill
{
    /// <summary>Seals up to <paramref name="batchSize"/> rows per round until none are left. Returns the number of rows sealed.</summary>
    public static async Task<long> RunAsync(NpgsqlDataSource privileged, IColumnSealer sealer, ColumnBackfillSpec spec, int batchSize, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(privileged);
        ArgumentNullException.ThrowIfNull(sealer);
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        foreach (var name in new[] { spec.Table, spec.KeyColumn, spec.PlainColumn, spec.CiphertextColumn, spec.NonceColumn, spec.KeyIdColumn })
        {
            if (!Identifier().IsMatch(name))
                throw new ArgumentException($"'{name}' is not a plain SQL identifier.", nameof(spec));
        }

        var extras = string.Join("", spec.ExtraSelects.Select(e => ", " + e + "::text"));
        var select = $"SELECT {spec.KeyColumn}, {spec.PlainColumn}::text{extras} FROM {spec.Table} " +
                     $"WHERE {spec.KeyColumn} > @after AND {spec.PlainColumn} IS NOT NULL AND {spec.CiphertextColumn} IS NULL " +
                     $"ORDER BY {spec.KeyColumn} LIMIT @batch";
        var update = $"UPDATE {spec.Table} SET {spec.CiphertextColumn} = @ct, {spec.NonceColumn} = @nonce, {spec.KeyIdColumn} = @key_id, {spec.PlainColumn} = NULL " +
                     $"WHERE {spec.KeyColumn} = @key AND {spec.CiphertextColumn} IS NULL";

        long sealedRows = 0;
        long after = long.MinValue;
        while (true)
        {
            var batch = new List<(long Key, string Plain, string?[] Extras)>();
            await using (var cmd = privileged.CreateCommand(select))
            {
                cmd.Parameters.AddWithValue("after", after);
                cmd.Parameters.AddWithValue("batch", batchSize);
                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var values = new string?[spec.ExtraSelects.Count];
                    for (var i = 0; i < values.Length; i++)
                        values[i] = reader.IsDBNull(2 + i) ? null : reader.GetString(2 + i);
                    batch.Add((reader.GetInt64(0), reader.GetString(1), values));
                }
            }

            if (batch.Count == 0)
                return sealedRows;

            foreach (var (key, plain, values) in batch)
            {
                var value = await sealer.SealAsync(Encoding.UTF8.GetBytes(plain), spec.ContextFor(key, values), cancellationToken).ConfigureAwait(false);
                await using var cmd = privileged.CreateCommand(update);
                cmd.Parameters.AddWithValue("ct", value.Ciphertext.ToArray());
                cmd.Parameters.AddWithValue("nonce", value.Nonce.ToArray());
                cmd.Parameters.AddWithValue("key_id", value.KeyId);
                cmd.Parameters.AddWithValue("key", key);
                sealedRows += await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                after = key;
            }
        }
    }

    /// <summary>
    /// Seals up to <paramref name="batchSize"/> rows per round for a table with a composite key, paging by row comparison over the key
    /// columns. Same guarantees as the single-key overload: resumable, idempotent, the plain column is nulled in the same statement.
    /// </summary>
    public static async Task<long> RunAsync(NpgsqlDataSource privileged, IColumnSealer sealer, CompositeColumnBackfillSpec spec, int batchSize, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(privileged);
        ArgumentNullException.ThrowIfNull(sealer);
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        if (spec.KeyColumns.Count < 1)
            throw new ArgumentException("A backfill needs at least one key column.", nameof(spec));
        foreach (var name in new[] { spec.Table, spec.PlainColumn, spec.CiphertextColumn, spec.NonceColumn, spec.KeyIdColumn }.Concat(spec.KeyColumns))
        {
            if (!Identifier().IsMatch(name))
                throw new ArgumentException($"'{name}' is not a plain SQL identifier.", nameof(spec));
        }

        var keys = spec.KeyColumns;
        var keyList = string.Join(", ", keys);
        var extras = string.Join("", spec.ExtraSelects.Select(e => ", " + e + "::text"));
        var seek = string.Join(", ", keys.Select((_, i) => "@k" + i.ToString(CultureInfo.InvariantCulture)));
        var after = "";
        var update = $"UPDATE {spec.Table} SET {spec.CiphertextColumn} = @ct, {spec.NonceColumn} = @nonce, {spec.KeyIdColumn} = @key_id, {spec.PlainColumn} = NULL " +
                     $"WHERE {string.Join(" AND ", keys.Select((k, i) => $"{k} = @k{i.ToString(CultureInfo.InvariantCulture)}"))} AND {spec.CiphertextColumn} IS NULL";

        long sealedRows = 0;
        object[]? last = null;
        while (true)
        {
            after = last is null ? "" : $"({keyList}) > ({seek}) AND ";
            var select = $"SELECT {keyList}, {spec.PlainColumn}::text{extras} FROM {spec.Table} " +
                         $"WHERE {after}{spec.PlainColumn} IS NOT NULL AND {spec.CiphertextColumn} IS NULL " +
                         $"ORDER BY {keyList} LIMIT @batch";
            var batch = new List<(object[] Key, string Plain, string?[] Extras)>();
            await using (var cmd = privileged.CreateCommand(select))
            {
                if (last is not null)
                {
                    for (var i = 0; i < last.Length; i++)
                        cmd.Parameters.AddWithValue("k" + i.ToString(CultureInfo.InvariantCulture), last[i]);
                }

                cmd.Parameters.AddWithValue("batch", batchSize);
                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var key = new object[keys.Count];
                    for (var i = 0; i < key.Length; i++)
                        key[i] = reader.GetValue(i);
                    var values = new string?[spec.ExtraSelects.Count];
                    for (var i = 0; i < values.Length; i++)
                        values[i] = reader.IsDBNull(keys.Count + 1 + i) ? null : reader.GetString(keys.Count + 1 + i);
                    batch.Add((key, reader.GetString(keys.Count), values));
                }
            }

            if (batch.Count == 0)
                return sealedRows;

            foreach (var (key, plain, values) in batch)
            {
                var keyText = key.Select(k => Convert.ToString(k, CultureInfo.InvariantCulture) ?? string.Empty).ToArray();
                var value = await sealer.SealAsync(Encoding.UTF8.GetBytes(plain), spec.ContextFor(keyText, values), cancellationToken).ConfigureAwait(false);
                await using var cmd = privileged.CreateCommand(update);
                cmd.Parameters.AddWithValue("ct", value.Ciphertext.ToArray());
                cmd.Parameters.AddWithValue("nonce", value.Nonce.ToArray());
                cmd.Parameters.AddWithValue("key_id", value.KeyId);
                for (var i = 0; i < key.Length; i++)
                    cmd.Parameters.AddWithValue("k" + i.ToString(CultureInfo.InvariantCulture), key[i]);
                sealedRows += await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                last = key;
            }
        }
    }

    [GeneratedRegex("^[a-z_][a-z0-9_]*$")]
    private static partial Regex Identifier();
}
