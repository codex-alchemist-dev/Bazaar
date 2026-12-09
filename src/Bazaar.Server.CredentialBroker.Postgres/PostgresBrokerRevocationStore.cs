using Bazaar.Server.Identity;
using Npgsql;

namespace Bazaar.Server.CredentialBroker.Postgres;

/// <summary>
/// Durable <see cref="IBrokerRevocationStore"/> over the append-only <c>broker_revocation</c> table. Fails closed: any database error
/// reaches the caller as an exception, never as "not revoked". A repeated revoke keeps the first row.
/// </summary>
public sealed class PostgresBrokerRevocationStore(NpgsqlDataSource dataSource, TimeProvider? timeProvider = null) : IBrokerRevocationStore
{
    private const string _insert =
        "INSERT INTO broker_revocation (kind, subject_id, revoked_at, reason) VALUES ($1, $2, $3, $4) ON CONFLICT (kind, subject_id) DO NOTHING";
    private const string _exists = "SELECT EXISTS (SELECT 1 FROM broker_revocation WHERE kind = $1 AND subject_id = $2)";

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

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
        await using var cmd = dataSource.CreateCommand(_insert);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = kind });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = subject });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = _time.GetUtcNow() });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = "revoked through the credential broker" });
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
