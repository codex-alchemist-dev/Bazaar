using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Identity.Kek;
using Npgsql;
using NpgsqlTypes;

namespace Bazaar.Server.Identity.Postgres;

/// <summary>
/// The KEK re-wrap store of <c>identity_asymmetric_key.sealed_private_key</c> (doc 14 "Asymmetric signing keys"). The column holds the value
/// <c>KekKeySealer</c> wrote: the KEK id in front (<see cref="KekSealedValue"/>), then the provider's wrapped bytes. The associated data of that
/// wrap is the one <c>Cdax.Identity.Signing</c> binds (purpose, version and algorithm), so it is rebuilt here from the row; a test pins it to the
/// real signing service. Rows are keyed by <c>purpose:&lt;version, 10 digits&gt;</c>. Retired rows hold no private key (crypto-shredded) and are not
/// listed. Replacement locks the row, checks the stored wrap still equals the expected one and writes the new KEK id and wrap in one transaction.
/// </summary>
public sealed class PostgresAsymmetricKeyRewrapStore(NpgsqlDataSource dataSource) : IKekKeyedRewrapStore
{
    // The key expression is also the sort key (C collation), so the keyset cursor and the order always agree.
    private const string _keyExpression = "(purpose || ':' || lpad(version::text, 10, '0')) COLLATE \"C\"";

    private const string _listSql = $"""
        SELECT purpose, version, algorithm, sealed_private_key FROM identity_asymmetric_key
        WHERE retired_at IS NULL AND length(sealed_private_key) > 0 AND ($1::text IS NULL OR {_keyExpression} > ($1::text COLLATE "C"))
        ORDER BY {_keyExpression}
        LIMIT $2
        """;

    private const string _lockSql = """
        SELECT sealed_private_key FROM identity_asymmetric_key
        WHERE purpose = $1 AND version = $2 AND retired_at IS NULL FOR UPDATE
        """;

    private const string _updateSql = "UPDATE identity_asymmetric_key SET sealed_private_key = $3 WHERE purpose = $1 AND version = $2";

    /// <inheritdoc />
    public async Task<IReadOnlyList<KekKeyedWrapRecord>> ListLiveWrapsAsync(string? afterKey, int limit, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand(_listSql);
        command.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = afterKey, NpgsqlDbType = NpgsqlDbType.Text });
        command.Parameters.Add(new NpgsqlParameter<int> { TypedValue = limit });

        var rows = new List<KekKeyedWrapRecord>(limit);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var purpose = reader.GetString(0);
            var version = reader.GetInt32(1);
            var aad = AssociatedData(purpose, version, reader.GetInt16(2));
            var sealedValue = reader.GetFieldValue<byte[]>(3);
            var key = KeyFor(purpose, version);
            rows.Add(KekSealedValue.TryParse(sealedValue, out var kekId, out var wrapped)
                ? new KekKeyedWrapRecord(key, kekId, wrapped.ToArray(), _ => aad)
                : new KekKeyedWrapRecord(key, string.Empty, sealedValue, _ => aad)); // Unreadable: it opens under no KEK, so the pass reports it.
        }

        return rows;
    }

    /// <inheritdoc />
    public async Task<bool> ReplaceWrapAsync(string key, ReadOnlyMemory<byte> expected, ReadOnlyMemory<byte> replacement, string kekId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kekId);
        var (purpose, version) = ParseKey(key);
        await using var connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        byte[] stored;
        await using (var select = new NpgsqlCommand(_lockSql, connection, tx))
        {
            select.Parameters.Add(new NpgsqlParameter<string> { TypedValue = purpose });
            select.Parameters.Add(new NpgsqlParameter<int> { TypedValue = version });
            await using var reader = await select.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return false;
            }

            stored = reader.GetFieldValue<byte[]>(0);
        }

        if (!KekSealedValue.TryParse(stored, out _, out var current) || !CryptographicOperations.FixedTimeEquals(current.Span, expected.Span))
        {
            return false;
        }

        await using (var update = new NpgsqlCommand(_updateSql, connection, tx))
        {
            update.Parameters.Add(new NpgsqlParameter<string> { TypedValue = purpose });
            update.Parameters.Add(new NpgsqlParameter<int> { TypedValue = version });
            update.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = KekSealedValue.Compose(kekId, replacement.Span), NpgsqlDbType = NpgsqlDbType.Bytea });
            await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return true;
    }

    private static string KeyFor(string purpose, int version) => purpose + ":" + version.ToString("D10", CultureInfo.InvariantCulture);

    private static (string Purpose, int Version) ParseKey(string key)
    {
        var split = key.LastIndexOf(':');
        if (split <= 0 || !int.TryParse(key.AsSpan(split + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var version))
        {
            throw new ArgumentException("Not an asymmetric key row key.", nameof(key));
        }

        return (key[..split], version);
    }

    /// <summary>The associated data <c>Cdax.Identity.Signing</c> binds a sealed private key to (its <c>SigningKeyService.Aad</c>).</summary>
    private static byte[] AssociatedData(string purpose, int version, short algorithm) =>
        Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"cdax.identity.signing.v1|{purpose}|{version}|{algorithm}"));
}
