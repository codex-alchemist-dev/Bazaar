using Bazaar.Server.Identity;
using Bazaar.Server.Identity.Leases;
using Npgsql;

namespace Bazaar.Server.Identity.Postgres;

/// <summary>
/// Durable <see cref="ICredentialDirectory"/> over <c>credential</c> (common 0019). It answers doc 14 "Access flow" step 1: whether an
/// agent has a usable Passport entry for a service. Only the credential id is returned, never ciphertext, nonce or handle, and the
/// query is read-only.
/// </summary>
/// <remarks>
/// A row matches when its <c>soul_id</c> is the agent's own id (text compare, as written), it is active, unexpired, and not
/// owner-class (no agent lease may name an owner credential). Install-scope rows have a NULL <c>soul_id</c> and never match.
/// When several rows match, the newest one wins.
/// </remarks>
public sealed class PostgresCredentialDirectory(NpgsqlDataSource dataSource, TimeProvider? timeProvider = null) : ICredentialDirectory
{
    private const string _find =
        "SELECT credential_id FROM credential " +
        "WHERE soul_id = $1 AND service = $2 AND status = 'active' AND kind <> 'owner' AND (expires_at IS NULL OR expires_at > $3) " +
        "ORDER BY created_at DESC LIMIT 1";

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    /// <inheritdoc />
    public async Task<CredentialId?> FindCredentialAsync(string agentId, string service, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(service);

        await using var cmd = dataSource.CreateCommand(_find);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = agentId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = service });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = _time.GetUtcNow() });
        var found = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return found is Guid id ? new CredentialId(id) : null;
    }
}
