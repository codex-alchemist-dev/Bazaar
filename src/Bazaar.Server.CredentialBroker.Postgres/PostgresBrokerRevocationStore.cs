using System.Text;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.ColumnSeal.Postgres;
using Bazaar.Server.Identity;
using Npgsql;

namespace Bazaar.Server.CredentialBroker.Postgres;

/// <summary>
/// Durable <see cref="IBrokerRevocationStore"/> over the append-only <c>broker_revocation</c> table. Fails closed: any database error
/// reaches the caller as an exception, never as "not revoked". A repeated revoke keeps the first row. The reason is sealed (doc 63 section 9, class A):
/// new rows hold ciphertext in <c>reason_ct</c> and leave <c>reason</c> NULL; rows from before migration credential_broker/0005 keep a plain reason
/// until the seal backfill runs. Revocation lookups read only <c>kind</c> and <c>subject_id</c>, so no plain structure column is split out.
/// </summary>
public sealed class PostgresBrokerRevocationStore(NpgsqlDataSource dataSource, IColumnSealer sealer, TimeProvider? timeProvider = null) : IBrokerRevocationStore
{
    private const string _reason = "revoked through the credential broker";
    private const string _insert =
        "INSERT INTO broker_revocation (kind, subject_id, revoked_at, reason, reason_ct, reason_nonce, reason_key_id) VALUES ($1, $2, $3, NULL, $4, $5, $6) " +
        "ON CONFLICT (kind, subject_id) DO NOTHING";
    private const string _readReason = "SELECT reason, reason_ct, reason_nonce, reason_key_id FROM broker_revocation WHERE kind = $1 AND subject_id = $2";
    private const string _exists = "SELECT EXISTS (SELECT 1 FROM broker_revocation WHERE kind = $1 AND subject_id = $2)";

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    /// <summary>The seal context of a revocation reason (doc 63 section 9, class A): bound to the table, column and the row's natural key, so a value cannot be moved to another row.</summary>
    public static ColumnSealContext ReasonContext(string kind, Guid subjectId) =>
        new("broker_revocation", "reason", kind + ":" + subjectId.ToString("D"), "credential_broker");

    /// <summary>
    /// How the privileged backfill seals reasons written before migration credential_broker/0005 (doc 63 section 9, "Append-only tables"). The table is
    /// append-only by trigger, so it runs in the command's append-only mode (<see cref="AppendOnlyBackfillAllowlist.BrokerRevocationAppendOnly"/>).
    /// </summary>
    public static CompositeColumnBackfillSpec BackfillSpec { get; } = new(
        "broker_revocation", ["kind", "subject_id"], "reason", "reason_ct", "reason_nonce", "reason_key_id",
        [],
        (key, _) => ReasonContext(key[0], Guid.Parse(key[1])));

    /// <summary>
    /// Reads the reason of a revocation: opened when sealed, as stored when the row is from before migration 0005. Null when the subject is not revoked.
    /// A value that cannot be opened (moved row, wrong key) throws; it is never read as "no reason".
    /// </summary>
    public async Task<string?> ReadReasonAsync(string kind, Guid subjectId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(kind);
        await using var cmd = dataSource.CreateCommand(_readReason);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = kind });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = subjectId });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        if (reader.IsDBNull(1))
        {
            return reader.IsDBNull(0) ? null : reader.GetString(0);
        }

        var value = new SealedColumnValue(reader.GetFieldValue<byte[]>(1), reader.GetFieldValue<byte[]>(2), reader.GetGuid(3));
        return Encoding.UTF8.GetString(await sealer.OpenAsync(value, ReasonContext(kind, subjectId), ct).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public Task RevokeLeaseAsync(LeaseId lease, CancellationToken ct = default) => InsertAsync("lease", lease.Value, ct);

    /// <inheritdoc />
    public Task RevokeSecretAsync(CredentialId credential, CancellationToken ct = default) => InsertAsync("secret", credential.Value, ct);

    /// <inheritdoc />
    public Task<bool> IsLeaseRevokedAsync(LeaseId lease, CancellationToken ct = default) => ExistsAsync("lease", lease.Value, ct);

    /// <inheritdoc />
    public Task<bool> IsSecretRevokedAsync(CredentialId credential, CancellationToken ct = default) => ExistsAsync("secret", credential.Value, ct);

    private async Task InsertAsync(string kind, Guid subject, CancellationToken ct)
    {
        var sealedReason = await sealer.SealAsync(Encoding.UTF8.GetBytes(_reason), ReasonContext(kind, subject), ct).ConfigureAwait(false);
        await using var cmd = dataSource.CreateCommand(_insert);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = kind });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = subject });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = _time.GetUtcNow() });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = sealedReason.Ciphertext.ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = sealedReason.Nonce.ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = sealedReason.KeyId });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task<bool> ExistsAsync(string kind, Guid subject, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_exists);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = kind });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = subject });
        return (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }
}
