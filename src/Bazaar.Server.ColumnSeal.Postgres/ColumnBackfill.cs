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
/// <see cref="ContextFor"/> receives each key column's value as invariant text, in <see cref="KeyColumns"/> order. <see cref="Derived"/>
/// lists plain columns that are filled from the old plain value in the same UPDATE (class E fields a payload had held, doc 63 section 9).
/// </summary>
public sealed record CompositeColumnBackfillSpec(
    string Table,
    IReadOnlyList<string> KeyColumns,
    string PlainColumn,
    string CiphertextColumn,
    string NonceColumn,
    string KeyIdColumn,
    IReadOnlyList<string> ExtraSelects,
    Func<IReadOnlyList<string>, IReadOnlyList<string?>, ColumnSealContext> ContextFor,
    IReadOnlyList<DerivedColumn>? Derived = null);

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
    public static Task<long> RunAsync(NpgsqlDataSource privileged, IColumnSealer sealer, CompositeColumnBackfillSpec spec, int batchSize, CancellationToken cancellationToken) =>
        RunAsync(privileged, sealer, spec, batchSize, observer: null, cancellationToken);

    /// <summary>The same as the overload without an observer; <paramref name="observer"/> hears each committed batch (counts only).</summary>
    public static Task<long> RunAsync(
        NpgsqlDataSource privileged, IColumnSealer sealer, CompositeColumnBackfillSpec spec, int batchSize, IColumnBackfillObserver? observer, CancellationToken cancellationToken) =>
        RunCoreAsync(privileged, sealer, spec, batchSize, appendOnly: null, observer, cancellationToken);

    /// <summary>
    /// Seals the old rows of an append-only table (doc 63 section 9, "Append-only tables"). The table must be on the code allowlist
    /// (<see cref="AppendOnlyBackfillAllowlist"/>) with exactly the trigger names given; anything else is refused before any statement runs.
    /// Each batch is one transaction on <paramref name="privileged"/>: DISABLE TRIGGER, the UPDATE, ENABLE TRIGGER, then a check that every
    /// copy of the trigger (the parent's clones on the partitions included) is enabled again, all before the commit. Any failure rolls the
    /// DDL back with the rows, so a stopped run never leaves a trigger lifted.
    /// </summary>
    public static Task<long> RunAppendOnlyAsync(
        NpgsqlDataSource privileged, IColumnSealer sealer, CompositeColumnBackfillSpec spec, AppendOnlyTable allowed, int batchSize,
        IColumnBackfillObserver? observer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(allowed);
        if (!AppendOnlyBackfillAllowlist.IsAllowed(allowed) || spec.Table != allowed.Table)
            throw new ColumnBackfillRefusedException($"'{spec.Table}' is not an append-only table that may be re-sealed.");
        return RunCoreAsync(privileged, sealer, spec, batchSize, allowed, observer, cancellationToken);
    }

    /// <summary>True when the table exists in the search path. A component that is disabled never creates its tables, so a whole-database plan or verify skips them.</summary>
    public static async Task<bool> TableExistsAsync(NpgsqlDataSource privileged, string table, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(privileged);
        if (!Identifier().IsMatch(table))
            throw new ArgumentException($"'{table}' is not a plain SQL identifier.", nameof(table));
        await using var cmd = privileged.CreateCommand("SELECT to_regclass(@name) IS NOT NULL");
        cmd.Parameters.AddWithValue("name", table);
        return (bool)(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    /// <summary>Counts the rows a run would seal: plain value present, no ciphertext. Touches nothing.</summary>
    public static async Task<long> CountRemainingAsync(NpgsqlDataSource privileged, CompositeColumnBackfillSpec spec, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(privileged);
        Validate(spec);
        await using var cmd = privileged.CreateCommand($"SELECT count(*) FROM {spec.Table} WHERE {spec.PlainColumn} IS NOT NULL AND {spec.CiphertextColumn} IS NULL");
        return (long)(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    private static void Validate(CompositeColumnBackfillSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.KeyColumns.Count < 1)
            throw new ArgumentException("A backfill needs at least one key column.", nameof(spec));
        var names = new[] { spec.Table, spec.PlainColumn, spec.CiphertextColumn, spec.NonceColumn, spec.KeyIdColumn }
            .Concat(spec.KeyColumns).Concat((spec.Derived ?? []).Select(d => d.Column));
        foreach (var name in names)
        {
            if (!Identifier().IsMatch(name))
                throw new ArgumentException($"'{name}' is not a plain SQL identifier.", nameof(spec));
        }
    }

    private static async Task<long> RunCoreAsync(
        NpgsqlDataSource privileged, IColumnSealer sealer, CompositeColumnBackfillSpec spec, int batchSize, AppendOnlyTable? appendOnly,
        IColumnBackfillObserver? observer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(privileged);
        ArgumentNullException.ThrowIfNull(sealer);
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        Validate(spec);

        var keys = spec.KeyColumns;
        var derived = spec.Derived ?? [];
        var keyList = string.Join(", ", keys);
        var extras = string.Join("", spec.ExtraSelects.Select(e => ", " + e + "::text"));
        var seek = string.Join(", ", keys.Select((_, i) => "@k" + i.ToString(CultureInfo.InvariantCulture)));
        var derivedSet = string.Concat(derived.Select((d, i) => $", {d.Column} = @d{i.ToString(CultureInfo.InvariantCulture)}"));
        var update = $"UPDATE {spec.Table} SET {spec.CiphertextColumn} = @ct, {spec.NonceColumn} = @nonce, {spec.KeyIdColumn} = @key_id, {spec.PlainColumn} = NULL{derivedSet} " +
                     $"WHERE {string.Join(" AND ", keys.Select((k, i) => $"{k} = @k{i.ToString(CultureInfo.InvariantCulture)}"))} AND {spec.CiphertextColumn} IS NULL";

        if (appendOnly is not null)
            await EnsureTriggersEnabledAsync(privileged, appendOnly, cancellationToken).ConfigureAwait(false);

        long sealedRows = 0;
        object[]? last = null;
        while (true)
        {
            var after = last is null ? "" : $"({keyList}) > ({seek}) AND ";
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

            // Everything that can fail without touching the table (sealing, deriving) happens before the transaction, so a trigger is lifted
            // only for the time the UPDATEs take.
            var prepared = new List<(object[] Key, SealedColumnValue Value, object?[] Derived)>(batch.Count);
            foreach (var (key, plain, values) in batch)
            {
                var keyText = key.Select(k => Convert.ToString(k, CultureInfo.InvariantCulture) ?? string.Empty).ToArray();
                var value = await sealer.SealAsync(Encoding.UTF8.GetBytes(plain), spec.ContextFor(keyText, values), cancellationToken).ConfigureAwait(false);
                prepared.Add((key, value, derived.Select(d => d.From(plain)).ToArray()));
            }

            long batchRows = 0;
            await using (var conn = await privileged.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
            await using (var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
            {
                if (appendOnly is not null)
                {
                    // A writer holding the table would stall the ALTER; fail the batch instead of waiting for ever.
                    await using (var timeout = new NpgsqlCommand("SET LOCAL lock_timeout = '15s'", conn, tx))
                        await timeout.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    foreach (var trigger in appendOnly.Triggers)
                    {
                        await using var disable = new NpgsqlCommand($"ALTER TABLE {appendOnly.Table} DISABLE TRIGGER {trigger}", conn, tx);
                        await disable.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    }
                }

                foreach (var (key, value, derivedValues) in prepared)
                {
                    await using var cmd = new NpgsqlCommand(update, conn, tx);
                    cmd.Parameters.AddWithValue("ct", value.Ciphertext.ToArray());
                    cmd.Parameters.AddWithValue("nonce", value.Nonce.ToArray());
                    cmd.Parameters.AddWithValue("key_id", value.KeyId);
                    for (var i = 0; i < key.Length; i++)
                        cmd.Parameters.AddWithValue("k" + i.ToString(CultureInfo.InvariantCulture), key[i]);
                    for (var i = 0; i < derivedValues.Length; i++)
                        cmd.Parameters.AddWithValue("d" + i.ToString(CultureInfo.InvariantCulture), derivedValues[i] ?? DBNull.Value);
                    batchRows += await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                if (appendOnly is not null)
                {
                    foreach (var trigger in appendOnly.Triggers)
                    {
                        await using var enable = new NpgsqlCommand($"ALTER TABLE {appendOnly.Table} ENABLE TRIGGER {trigger}", conn, tx);
                        await enable.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    }

                    // Checked inside the transaction, on its own connection state: a trigger that is not enabled aborts the batch and the run.
                    await EnsureTriggersEnabledAsync(conn, tx, appendOnly, cancellationToken).ConfigureAwait(false);
                }

                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            }

            sealedRows += batchRows;
            last = batch[^1].Key;
            if (observer is not null)
                await observer.BatchSealedAsync(spec.Table, spec.PlainColumn, batchRows, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// True when every copy of each allowlisted trigger (on the table and, for a partitioned table, on every partition) is enabled
    /// (<c>pg_trigger.tgenabled = 'O'</c>), and at least one copy exists. Used by the run guard and by <c>verify</c>.
    /// </summary>
    public static async Task<bool> TriggersEnabledAsync(NpgsqlDataSource privileged, AppendOnlyTable table, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(privileged);
        ArgumentNullException.ThrowIfNull(table);
        await using var cmd = privileged.CreateCommand(_triggerCheckSql);
        cmd.Parameters.AddWithValue("table", table.Table);
        cmd.Parameters.AddWithValue("names", table.Triggers.ToArray());
        return await ReadTriggerCheckAsync(cmd, table, cancellationToken).ConfigureAwait(false);
    }

    private static async Task EnsureTriggersEnabledAsync(NpgsqlDataSource privileged, AppendOnlyTable table, CancellationToken cancellationToken)
    {
        if (!await TriggersEnabledAsync(privileged, table, cancellationToken).ConfigureAwait(false))
            throw new ColumnBackfillRefusedException($"The append-only trigger of '{table.Table}' is missing or not enabled; nothing was changed.");
    }

    private static async Task EnsureTriggersEnabledAsync(NpgsqlConnection conn, NpgsqlTransaction tx, AppendOnlyTable table, CancellationToken cancellationToken)
    {
        await using var cmd = new NpgsqlCommand(_triggerCheckSql, conn, tx);
        cmd.Parameters.AddWithValue("table", table.Table);
        cmd.Parameters.AddWithValue("names", table.Triggers.ToArray());
        if (!await ReadTriggerCheckAsync(cmd, table, cancellationToken).ConfigureAwait(false))
            throw new ColumnBackfillRefusedException($"The append-only trigger of '{table.Table}' is not enabled after the batch; the batch was rolled back.");
    }

    // For each name: the copies that exist and the copies not enabled. Statement-level triggers (the BEFORE TRUNCATE guard) are not
    // listed in the allowlist and are never touched.
    private const string _triggerCheckSql = """
        SELECT n.name, count(t.oid) AS copies, count(t.oid) FILTER (WHERE t.tgenabled <> 'O') AS not_enabled
        FROM unnest(@names::text[]) AS n(name)
        LEFT JOIN pg_trigger t ON t.tgname = n.name AND NOT t.tgisinternal
             AND (t.tgrelid = @table::regclass OR t.tgrelid IN (SELECT relid FROM pg_partition_tree(@table::regclass)))
        GROUP BY n.name
        """;

    private static async Task<bool> ReadTriggerCheckAsync(NpgsqlCommand cmd, AppendOnlyTable table, CancellationToken cancellationToken)
    {
        var seen = 0;
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            seen++;
            if (reader.GetInt64(1) == 0 || reader.GetInt64(2) != 0)
                return false;
        }

        return seen == table.Triggers.Count;
    }

    [GeneratedRegex("^[a-z_][a-z0-9_]*$")]
    private static partial Regex Identifier();
}
