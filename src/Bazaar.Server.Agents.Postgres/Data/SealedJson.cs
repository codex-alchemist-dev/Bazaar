using System.Text;
using Bazaar.Server.ColumnSeal;
using Npgsql;

namespace Bazaar.Server.Agents.Postgres;

/// <summary>
/// Seals and opens one JSON column that is stored beside its <c>_ct</c>, <c>_nonce</c> and <c>_key_id</c> columns (doc 63 section 9, class A).
/// Public so the other Postgres modules whose tables follow the same pattern (the Orrery triggers and fires) share one implementation.
/// </summary>
public static class SealedJson
{
    /// <summary>Seals <paramref name="json"/> under <paramref name="context"/>.</summary>
    public static async Task<SealedColumnValue> SealAsync(IColumnSealer sealer, string json, ColumnSealContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sealer);
        ArgumentNullException.ThrowIfNull(json);
        return await sealer.SealAsync(Encoding.UTF8.GetBytes(json), context, ct).ConfigureAwait(false);
    }

    /// <summary>Binds the three sealed parameters (<c>name_ct</c>, <c>name_nonce</c>, <c>name_key_id</c>), or NULLs when <paramref name="value"/> is null.</summary>
    public static void AddParameters(NpgsqlParameterCollection parameters, string name, SealedColumnValue? value)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        parameters.AddWithValue(name + "_ct", value is { } v ? v.Ciphertext.ToArray() : DBNull.Value);
        parameters.AddWithValue(name + "_nonce", value is { } w ? w.Nonce.ToArray() : DBNull.Value);
        parameters.AddWithValue(name + "_key_id", value is { } x ? x.KeyId : DBNull.Value);
    }

    /// <summary>
    /// Reads a column that is either sealed or, for a row from before the seal migration, still plain. <paramref name="plainOrdinal"/> is
    /// the plain column read as text; the three sealed columns follow at <paramref name="sealedOrdinal"/>. Returns null when both are NULL.
    /// </summary>
    public static async Task<string?> ReadAsync(
        IColumnSealer sealer, NpgsqlDataReader reader, int plainOrdinal, int sealedOrdinal, ColumnSealContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sealer);
        ArgumentNullException.ThrowIfNull(reader);
        if (reader.IsDBNull(sealedOrdinal))
            return reader.IsDBNull(plainOrdinal) ? null : reader.GetString(plainOrdinal);

        var value = new SealedColumnValue(
            reader.GetFieldValue<byte[]>(sealedOrdinal), reader.GetFieldValue<byte[]>(sealedOrdinal + 1), reader.GetGuid(sealedOrdinal + 2));
        return Encoding.UTF8.GetString(await sealer.OpenAsync(value, context, ct).ConfigureAwait(false));
    }
}
