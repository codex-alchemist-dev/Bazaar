using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Model;
using Bazaar.Server.Gc.Read;
using Npgsql;

namespace Bazaar.Server.Gc.Postgres;

/// <summary>Reads every version of one message from <c>gc_message_version</c> and opens its text through the body codec.</summary>
public sealed class PgGcMessageVersionSource(NpgsqlDataSource dataSource, IGcBodyCodec bodies) : IGcMessageVersionSource
{
    private const string _sql = """
        SELECT version, seq, body_ct, body_nonce, key_id, editor_id, created_at, withdrawn_by_import
        FROM gc_message_version
        WHERE gc_id = $1 AND message_id = $2
        ORDER BY version
        """;

    /// <inheritdoc />
    public async Task<IReadOnlyList<MessageVersionRecord>> ListVersionsAsync(Guid gcId, Guid messageId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_sql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gcId });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = messageId });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);

        var versions = new List<MessageVersionRecord>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var text = string.Empty;
            if (!reader.IsDBNull(2))
            {
                ReadOnlyMemory<byte> ciphertext = reader.GetFieldValue<byte[]>(2);
                ReadOnlyMemory<byte> nonce = reader.IsDBNull(3) ? ReadOnlyMemory<byte>.Empty : reader.GetFieldValue<byte[]>(3);
                var keyId = reader.IsDBNull(4) ? Guid.Empty : reader.GetGuid(4);
                text = await bodies.OpenAsync(ciphertext, keyId, nonce, ct).ConfigureAwait(false) ?? GcBodyText.ErasedText;
            }

            versions.Add(new MessageVersionRecord(
                gcId,
                messageId,
                reader.GetInt32(0),
                text,
                reader.GetGuid(5),
                reader.GetInt64(1),
                reader.GetFieldValue<DateTimeOffset>(6),
                reader.IsDBNull(7) ? null : reader.GetString(7)));
        }

        return versions;
    }
}
