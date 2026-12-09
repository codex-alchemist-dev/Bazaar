using System.Security.Cryptography;
using Bazaar.Secrets;
using Bazaar.Server.Identity.Kek;
using Npgsql;
using NpgsqlTypes;

namespace Bazaar.Server.Identity.Postgres;

/// <summary>
/// The KEK re-wrap store of the access-token signing key wraps that live in the secret store (<c>signing-key.&lt;dek id&gt;</c>, doc 14 "One secret
/// store"). Each such secret is the signing key wrapped by the host KEK (<c>SigningKeyKekWrapper</c>) with the dek id bytes as associated data;
/// <c>identity_signing_key.kek_id</c> says which KEK wrapped it, and the signer refuses a row whose id is not the active KEK's. A replacement
/// therefore moves two things: the index row's <c>kek_id</c> first, then the secret. A crash between them leaves the secret on the old wrap and the
/// index on the new id, which fails closed (the signer refuses the key) and is finished by the next pass, because the old wrap still does not open
/// under the target KEK. Rows whose secret is gone (cleared after the grace period) are skipped. Without a secret store nothing is listed (the legacy
/// <c>soul_dek</c> rows are covered by <c>PostgresSoulDekRewrapStore</c>).
/// </summary>
public sealed class SecretStoreSigningKeyRewrapStore(NpgsqlDataSource dataSource, ISecretStore? secrets) : IKekRewrapStore
{
    private const string _listSql = """
        SELECT dek_id FROM identity_signing_key
        WHERE key_cleared_at IS NULL AND ($1::uuid IS NULL OR dek_id > $1)
        ORDER BY dek_id
        LIMIT $2
        """;

    private const string _setKekIdSql = "UPDATE identity_signing_key SET kek_id = $2 WHERE dek_id = $1 AND key_cleared_at IS NULL";

    private static readonly HostCaller _caller = new(Bazaar.Server.Identity.GitHubApp.SecretStoreGitHubAppKeyStore.Component);

    /// <inheritdoc />
    public async Task<IReadOnlyList<KekWrapRecord>> ListLiveWrapsAsync(Guid? afterId, int limit, CancellationToken ct)
    {
        var rows = new List<KekWrapRecord>(limit);
        if (secrets is null)
        {
            return rows;
        }

        // Keep paging past index rows whose secret is gone, so a short page never reads as the end of the table.
        var cursor = afterId;
        while (rows.Count < limit)
        {
            var ids = await PageAsync(cursor, limit - rows.Count, ct).ConfigureAwait(false);
            if (ids.Count == 0)
            {
                break;
            }

            foreach (var id in ids)
            {
                cursor = id;
                var wrapped = await ReadAsync(secrets, id, ct).ConfigureAwait(false);
                if (wrapped is not null)
                {
                    rows.Add(new KekWrapRecord(id, wrapped, id.ToByteArray()));
                }
            }
        }

        return rows;
    }

    /// <inheritdoc />
    public async Task<bool> ReplaceWrapAsync(Guid id, ReadOnlyMemory<byte> expected, ReadOnlyMemory<byte> replacement, string kekId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kekId);
        if (secrets is null)
        {
            return false;
        }

        var current = await ReadAsync(secrets, id, ct).ConfigureAwait(false);
        if (current is null || !CryptographicOperations.FixedTimeEquals(current, expected.Span))
        {
            return false;
        }

        await using (var command = dataSource.CreateCommand(_setKekIdSql))
        {
            command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id, NpgsqlDbType = NpgsqlDbType.Uuid });
            command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = kekId, NpgsqlDbType = NpgsqlDbType.Text });
            if (await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) != 1)
            {
                return false;
            }
        }

        using var value = new SecretValue(replacement.Span);
        await secrets.PutAsync(_caller, SecretScope.Installation, SecretStoreSigningKeyStore.NameFor(id), value, ct).ConfigureAwait(false);
        return true;
    }

    private async Task<List<Guid>> PageAsync(Guid? after, int limit, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand(_listSql);
        command.Parameters.Add(new NpgsqlParameter<Guid?> { TypedValue = after, NpgsqlDbType = NpgsqlDbType.Uuid });
        command.Parameters.Add(new NpgsqlParameter<int> { TypedValue = limit });
        var ids = new List<Guid>(limit);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids;
    }

    private static async Task<byte[]?> ReadAsync(ISecretStore secrets, Guid id, CancellationToken ct)
    {
        try
        {
            using var value = await secrets.GetAsync(
                _caller,
                SecretScope.Installation,
                SecretStoreSigningKeyStore.NameFor(id),
                new SecretPurpose(SecretStoreSigningKeyStore.ReadPurposeValue),
                ct).ConfigureAwait(false);
            return value.Bytes.ToArray();
        }
        catch (SecretNotFoundException)
        {
            return null; // Cleared after the grace period: no wrap to move.
        }
    }
}
