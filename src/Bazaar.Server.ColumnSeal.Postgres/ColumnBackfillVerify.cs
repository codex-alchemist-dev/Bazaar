using System.Globalization;
using Npgsql;

namespace Bazaar.Server.ColumnSeal.Postgres;

/// <summary>What <c>verify</c> found for one sealed column. Counts only, never content.</summary>
/// <param name="PlainRemaining">Rows with a plain value and no ciphertext: still to seal.</param>
/// <param name="Both">Rows with both forms. The table CHECK forbids this, so a non-zero count means the CHECK is missing or was bypassed.</param>
/// <param name="Neither">Rows with neither form. Legitimate for a column that was never set; reported so the operator can compare with the plan.</param>
/// <param name="Sampled">How many sealed rows were opened.</param>
/// <param name="SampleFailures">How many of those did not open under their context.</param>
public sealed record ColumnBackfillVerifyReport(long PlainRemaining, long Both, long Neither, long Sampled, long SampleFailures)
{
    /// <summary>True when nothing is left to seal, no row has both forms and every sampled row opens.</summary>
    public bool Clean => PlainRemaining == 0 && Both == 0 && SampleFailures == 0;
}

public static partial class ColumnBackfill
{
    /// <summary>Counts the three row forms of a sealed column and opens the newest <paramref name="sampleSize"/> sealed rows under their contexts. Read-only.</summary>
    public static async Task<ColumnBackfillVerifyReport> VerifyAsync(
        NpgsqlDataSource privileged, IColumnSealer sealer, CompositeColumnBackfillSpec spec, int sampleSize, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(privileged);
        ArgumentNullException.ThrowIfNull(sealer);
        ArgumentOutOfRangeException.ThrowIfNegative(sampleSize);
        Validate(spec);

        long plain, both, neither;
        await using (var cmd = privileged.CreateCommand($"""
            SELECT count(*) FILTER (WHERE {spec.PlainColumn} IS NOT NULL AND {spec.CiphertextColumn} IS NULL),
                   count(*) FILTER (WHERE {spec.PlainColumn} IS NOT NULL AND {spec.CiphertextColumn} IS NOT NULL),
                   count(*) FILTER (WHERE {spec.PlainColumn} IS NULL AND {spec.CiphertextColumn} IS NULL)
            FROM {spec.Table}
            """))
        await using (var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            plain = reader.GetInt64(0);
            both = reader.GetInt64(1);
            neither = reader.GetInt64(2);
        }

        var keys = spec.KeyColumns;
        var keyList = string.Join(", ", keys);
        var extras = string.Join("", spec.ExtraSelects.Select(e => ", " + e + "::text"));
        long sampled = 0, failures = 0;
        await using (var cmd = privileged.CreateCommand(
            $"SELECT {keyList}{extras}, {spec.CiphertextColumn}, {spec.NonceColumn}, {spec.KeyIdColumn} FROM {spec.Table} " +
            $"WHERE {spec.CiphertextColumn} IS NOT NULL ORDER BY {string.Join(", ", keys.Select(k => k + " DESC"))} LIMIT @n"))
        {
            cmd.Parameters.AddWithValue("n", sampleSize);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var sealedAt = keys.Count + spec.ExtraSelects.Count;
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                sampled++;
                var keyText = new string[keys.Count];
                for (var i = 0; i < keyText.Length; i++)
                    keyText[i] = Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture) ?? string.Empty;
                var values = new string?[spec.ExtraSelects.Count];
                for (var i = 0; i < values.Length; i++)
                    values[i] = reader.IsDBNull(keys.Count + i) ? null : reader.GetString(keys.Count + i);
                var value = new SealedColumnValue(
                    reader.GetFieldValue<byte[]>(sealedAt), reader.GetFieldValue<byte[]>(sealedAt + 1), reader.GetGuid(sealedAt + 2));
                try
                {
                    (await sealer.OpenAsync(value, spec.ContextFor(keyText, values), cancellationToken).ConfigureAwait(false)).AsSpan().Clear();
                }
                catch (ColumnSealException)
                {
                    failures++;
                }
            }
        }

        return new ColumnBackfillVerifyReport(plain, both, neither, sampled, failures);
    }
}
