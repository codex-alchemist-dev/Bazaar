using System.Security.Cryptography;
using System.Text;
using Bazaar.Roles.Abstractions;
using Bazaar.Server.WebAdmin;
using Npgsql;

namespace Bazaar.Server.SignIn.Postgres;

/// <summary>
/// The durable <see cref="IAdminSessionStore"/> over <c>admin_session</c> (migration <c>signin/0002_admin_session.sql</c>, doc 51
/// Session; PROPOSED). Same behavior as the in-memory store: the cookie is 32 random bytes (base64url), only its SHA-256 hash (lowercase
/// hex) is kept as the id, a session ends at its absolute expiry or after the sliding window with no use, a revoked principal or device
/// ends it on the next request, and each validate slides it. Expiry is judged against the caller's <c>now</c>, not the database clock.
/// A session therefore survives a server restart and is shared with the bazaar-tui process.
/// </summary>
public sealed class PostgresAdminSessionStore : IAdminSessionStore
{
    internal const string InsertSql =
        "INSERT INTO admin_session (id, principal_id, principal_kind, device_id, issued_at, last_seen, absolute_expiry) " +
        "VALUES ($1, $2, $3, $4, $5, $6, $7)";

    /// <summary>Drops sessions past their absolute expiry or idle past the sliding window (neither can validate again).</summary>
    internal const string SweepSql =
        "DELETE FROM admin_session WHERE absolute_expiry <= $1 OR last_seen <= $2";

    internal const string SelectSql =
        "SELECT principal_id, principal_kind, device_id, issued_at, last_seen, absolute_expiry FROM admin_session WHERE id = $1";

    internal const string DeleteSql = "DELETE FROM admin_session WHERE id = $1";

    /// <summary>Slides the session; <c>GREATEST</c> keeps last_seen from moving backwards under a racing validate.</summary>
    internal const string SlideSql =
        "UPDATE admin_session SET last_seen = GREATEST(last_seen, $2) WHERE id = $1 RETURNING last_seen";

    private readonly NpgsqlDataSource _dataSource;
    private readonly AdminSessionOptions _options;
    private readonly IAdminRevocationCheck _revocation;

    public PostgresAdminSessionStore(NpgsqlDataSource dataSource, AdminSessionOptions options, IAdminRevocationCheck revocation)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(revocation);
        _dataSource = dataSource;
        _options = options.Clamped();
        _revocation = revocation;
    }

    public async Task<CreatedPanelSession> CreateAsync(AdminIdentity identity, DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        var cookie = Base64Url(RandomNumberGenerator.GetBytes(32));
        var session = new PanelSession(
            HashHex(cookie), identity.PrincipalId, identity.Kind, identity.DeviceId, now, now, now + _options.Absolute);

        await using (var sweep = _dataSource.CreateCommand(SweepSql))
        {
            sweep.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
            sweep.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now - _options.Sliding });
            await sweep.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using var cmd = _dataSource.CreateCommand(InsertSql);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = session.Id });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = session.PrincipalId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = session.Kind.ToString() });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = session.DeviceId });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = session.IssuedAt });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = session.LastSeen });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = session.AbsoluteExpiry });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return new CreatedPanelSession(cookie, session);
    }

    public async Task<PanelSession?> ValidateAsync(string cookieValue, DateTimeOffset now, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(cookieValue) || cookieValue.Length > 256)
        {
            return null;
        }

        var id = HashHex(cookieValue);
        var session = await ReadAsync(id, ct).ConfigureAwait(false);
        if (session is null)
        {
            return null;
        }

        if (now >= session.AbsoluteExpiry || now >= session.LastSeen + _options.Sliding)
        {
            await DeleteAsync(id, ct).ConfigureAwait(false);
            return null;
        }

        if (await _revocation.IsRevokedAsync(session.PrincipalId, session.DeviceId, ct).ConfigureAwait(false))
        {
            await DeleteAsync(id, ct).ConfigureAwait(false);
            return null;
        }

        await using var slide = _dataSource.CreateCommand(SlideSql);
        slide.Parameters.Add(new NpgsqlParameter<string> { TypedValue = id });
        slide.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
        var lastSeen = await slide.ExecuteScalarAsync(ct).ConfigureAwait(false);
        // Revoked by another process between the read and the slide: the row is gone.
        return lastSeen is DateTime seen ? session with { LastSeen = new DateTimeOffset(seen, TimeSpan.Zero) } : null;
    }

    public async Task RevokeAsync(string sessionId, CancellationToken ct = default)
    {
        if (sessionId is not null)
        {
            await DeleteAsync(sessionId, ct).ConfigureAwait(false);
        }
    }

    private async Task<PanelSession?> ReadAsync(string id, CancellationToken ct)
    {
        await using var cmd = _dataSource.CreateCommand(SelectSql);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = id });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false) ||
            !Enum.TryParse<PrincipalKind>(reader.GetString(1), ignoreCase: false, out var kind) || !Enum.IsDefined(kind))
        {
            return null;
        }

        return new PanelSession(
            id,
            reader.GetGuid(0),
            kind,
            reader.GetGuid(2),
            reader.GetFieldValue<DateTimeOffset>(3),
            reader.GetFieldValue<DateTimeOffset>(4),
            reader.GetFieldValue<DateTimeOffset>(5));
    }

    private async Task DeleteAsync(string id, CancellationToken ct)
    {
        await using var cmd = _dataSource.CreateCommand(DeleteSql);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = id });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static string HashHex(string cookie) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(cookie)));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
