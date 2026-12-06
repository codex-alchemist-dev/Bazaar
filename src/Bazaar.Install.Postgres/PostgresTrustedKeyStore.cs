using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bazaar.Install.Trust;
using Bazaar.Server.Security.Audit;
using Npgsql;

namespace Bazaar.Install.Postgres;

/// <summary>
/// The durable <see cref="ITrustedKeyStore"/> over <c>module_trusted_key</c> (doc 48 section 1). Lookups are synchronous because the
/// interface is; they return null for an unknown id and for any failure, so a database fault reads as an unknown key and the
/// signature verifier fails closed. Found keys are cached for a short TTL (<c>cacheTtl</c>, default 30 seconds): the store owns each
/// <see cref="TrustedModuleKey.PublicKey"/> and disposes it when the entry is replaced, so a caller must not hold a key across that TTL.
/// Adding and revoking a key write their audit entry (<c>module_trust.key_added</c>, <c>module_trust.key_revoked</c>) in the same transaction (docs 32 and 61);
/// with no audit log composed both refuse, so a trust change is never unrecorded. Lookups do not need the audit log.
/// </summary>
public sealed class PostgresTrustedKeyStore(NpgsqlDataSource dataSource, TimeProvider? timeProvider = null, TimeSpan? cacheTtl = null, ITransactionalAuditLog? audit = null) : ITrustedKeyStore
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly TrustedKeyCache _cache = new(timeProvider ?? TimeProvider.System, cacheTtl ?? TimeSpan.FromSeconds(30));

    /// <inheritdoc />
    public TrustedModuleKey? Find(string keyId)
    {
        ArgumentNullException.ThrowIfNull(keyId);
        return _cache.GetOrLoad(keyId, LoadRow);
    }

    /// <summary>Adds a key. Rejects a key that is not P-256, an id that is not printable ASCII, and a duplicate id.</summary>
    /// <exception cref="InvalidOperationException">No audit log is composed; nothing is written.</exception>
    /// <exception cref="ArgumentException">The key, its id, its publisher id or its validity window is refused, or the id already exists.</exception>
    public async Task AddAsync(TrustedModuleKey key, string actor, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!ModuleText.IsToken(key.KeyId) || !ModuleText.IsToken(key.PublisherId))
        {
            throw new ArgumentException("Key and publisher ids must be printable ASCII without spaces, at most 256 characters.", nameof(key));
        }

        if (!TrustedKeyRow.IsNistP256(key.PublicKey))
        {
            throw new ArgumentException("Trusted module keys must be ECDSA P-256.", nameof(key));
        }

        if (key.NotAfter <= key.NotBefore)
        {
            throw new ArgumentException("A trusted key's validity must end after it begins.", nameof(key));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        var log = RequireAudit();
        var spki = key.PublicKey.ExportSubjectPublicKeyInfo();
        var now = _timeProvider.GetUtcNow();
        var revokedAt = key.Revoked ? (DateTimeOffset?)now : null;
        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (var cmd = new NpgsqlCommand(
            "INSERT INTO module_trusted_key (key_id, publisher_id, public_key_spki, not_before, not_after, revoked_at, module_id_scopes) "
            + "VALUES ($1, $2, $3, $4, $5, $6, $7) ON CONFLICT (key_id) DO NOTHING", conn, tx))
        {
            cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = key.KeyId });
            cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = key.PublisherId });
            cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = spki });
            cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = key.NotBefore });
            cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = key.NotAfter });
            cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset?> { TypedValue = revokedAt });
            cmd.Parameters.Add(new NpgsqlParameter<string[]> { TypedValue = key.ModuleIdScopes.ToArray() });
            if (await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) != 1)
            {
                throw new ArgumentException("A trusted key with this id already exists.", nameof(key));
            }
        }

        await log.AppendInTransactionAsync(conn, tx, Entry(now, actor, "module_trust.key_added", key.KeyId, key.PublisherId, key.NotBefore, key.NotAfter, key.ModuleIdScopes.ToArray(), key.Revoked), ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        _cache.Invalidate(key.KeyId);
    }

    /// <summary>Revokes a key. A revoked key never verifies. Returns false when the id is unknown or already revoked.</summary>
    /// <exception cref="InvalidOperationException">No audit log is composed; nothing is written.</exception>
    public async Task<bool> RevokeAsync(string keyId, string actor, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(keyId);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        var log = RequireAudit();
        var now = _timeProvider.GetUtcNow();
        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        string? publisher = null;
        await using (var cmd = new NpgsqlCommand(
            "UPDATE module_trusted_key SET revoked_at = $2 WHERE key_id = $1 AND revoked_at IS NULL RETURNING publisher_id", conn, tx))
        {
            cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = keyId });
            cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
            publisher = (string?)await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        }

        if (publisher is null)
        {
            return false;
        }

        await log.AppendInTransactionAsync(conn, tx, Entry(now, actor, "module_trust.key_revoked", keyId, publisher, null, null, null, true), ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        _cache.Invalidate(keyId);
        return true;
    }

    private ITransactionalAuditLog RequireAudit() =>
        audit ?? throw new InvalidOperationException("Trusted key changes need the audit log; none is composed, so nothing was written.");

    /// <summary>The audit payload: ids, window and scopes only. The key itself is public but is not copied into the log.</summary>
    private static AuditEntry Entry(DateTimeOffset at, string actor, string kind, string keyId, string publisherId, DateTimeOffset? notBefore, DateTimeOffset? notAfter, string[]? scopes, bool revoked)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("key_id", keyId);
            w.WriteString("publisher_id", publisherId);
            if (notBefore is { } nb) w.WriteString("not_before", nb);
            if (notAfter is { } na) w.WriteString("not_after", na);
            if (scopes is not null)
            {
                w.WriteStartArray("module_id_scopes");
                foreach (var scope in scopes) w.WriteStringValue(scope);
                w.WriteEndArray();
            }

            w.WriteBoolean("revoked", revoked);
            w.WriteEndObject();
        }

        return new AuditEntry(at, actor, kind, Encoding.UTF8.GetString(ms.ToArray()));
    }

    /// <summary>One lookup. Any failure is a miss: the interface promises lookups never throw.</summary>
    private TrustedModuleKey? LoadRow(string keyId)
    {
        try
        {
            using var cmd = dataSource.CreateCommand(
                "SELECT publisher_id, public_key_spki, not_before, not_after, revoked_at IS NOT NULL, module_id_scopes "
                + "FROM module_trusted_key WHERE key_id = $1");
            cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = keyId });
            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            return TrustedKeyRow.TryToKey(
                keyId,
                reader.GetString(0),
                reader.GetFieldValue<byte[]>(1),
                reader.GetFieldValue<DateTimeOffset>(2),
                reader.GetFieldValue<DateTimeOffset>(3),
                reader.GetBoolean(4),
                reader.GetFieldValue<string[]>(5));
        }
        catch (Exception)
        {
            return null;
        }
    }
}
