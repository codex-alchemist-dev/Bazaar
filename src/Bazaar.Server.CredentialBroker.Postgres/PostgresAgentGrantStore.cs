using System.Text;
using System.Text.Json;
using Bazaar.Server.Identity;
using Bazaar.Server.Security.Audit;
using Npgsql;
using NpgsqlTypes;

namespace Bazaar.Server.CredentialBroker.Postgres;

/// <summary>
/// <see cref="IAgentGrantSource"/> (read) and <see cref="IAgentGrantAdmin"/> (write) over <c>broker_agent_grant</c>. Reads fail closed:
/// a database error throws, and an unreadable row (unknown kind, owner-class kind) throws as well, never "granted". Writes need an owner
/// approval id and append their audit entry in the same transaction.
/// </summary>
public sealed class PostgresAgentGrantStore(NpgsqlDataSource dataSource, ITransactionalAuditLog audit, TimeProvider? timeProvider = null)
    : IAgentGrantSource, IAgentGrantAdmin
{
    internal const string AuditActor = "credential-broker";
    internal const string GrantedKind = "credential.grant.written";
    internal const string RevokedKind = "credential.grant.revoked";

    private static readonly string[] _levels = ["read", "write", "admin"];

    private const string _select =
        "SELECT credential_kind, installation_id, repositories::text, permissions::text FROM broker_agent_grant " +
        "WHERE agent_id = $1 AND service = $2 AND revoked_at IS NULL";
    private const string _retire =
        "UPDATE broker_agent_grant SET revoked_at = $3, revoked_approval = $4 WHERE agent_id = $1 AND service = $2 AND revoked_at IS NULL";
    private const string _insert =
        "INSERT INTO broker_agent_grant (grant_id, agent_id, service, credential_kind, installation_id, repositories, permissions, granted_at, granted_approval) " +
        "VALUES ($1, $2, $3, $4, $5, $6::jsonb, $7::jsonb, $8, $9)";

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    /// <inheritdoc />
    public async Task<AgentGrant?> GetGrantAsync(string agentId, string service, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(service);
        await using var cmd = dataSource.CreateCommand(_select);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = agentId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = service });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        var kind = KindFromText(reader.GetString(0));
        return new AgentGrant(kind, reader.GetInt64(1), ReadRepositories(reader.GetString(2)), ReadPermissions(reader.GetString(3)));
    }

    /// <inheritdoc />
    public async Task GrantAsync(string agentId, string service, AgentGrant grant, Guid approvalId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(service);
        ArgumentNullException.ThrowIfNull(grant);
        Validate(grant, approvalId);
        var now = _time.GetUtcNow();
        var kind = KindToText(grant.CredentialKind);

        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await LockAsync(conn, tx, agentId, service, ct).ConfigureAwait(false);
        await RetireAsync(conn, tx, agentId, service, now, approvalId, ct).ConfigureAwait(false);
        await using (var cmd = new NpgsqlCommand(_insert, conn, tx))
        {
            cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = Guid.NewGuid() });
            cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = agentId });
            cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = service });
            cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = kind });
            cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = grant.InstallationId });
            cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = WriteRepositories(grant.Repositories) });
            cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = WritePermissions(grant.Permissions) });
            cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
            cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = approvalId });
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await audit.AppendInTransactionAsync(conn, tx, Entry(now, GrantedKind, agentId, service, approvalId, kind), ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<bool> RevokeGrantAsync(string agentId, string service, Guid approvalId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(service);
        RequireApproval(approvalId);
        var now = _time.GetUtcNow();

        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await LockAsync(conn, tx, agentId, service, ct).ConfigureAwait(false);
        if (!await RetireAsync(conn, tx, agentId, service, now, approvalId, ct).ConfigureAwait(false))
        {
            return false;
        }

        await audit.AppendInTransactionAsync(conn, tx, Entry(now, RevokedKind, agentId, service, approvalId, null), ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Checks a grant before it is written. Public to tests as a pure function.</summary>
    internal static void Validate(AgentGrant grant, Guid approvalId)
    {
        RequireApproval(approvalId);
        if (grant.CredentialKind == CredentialKind.Owner)
        {
            throw new ArgumentException("An owner-class credential is never granted to an agent.", nameof(grant));
        }

        if (!Enum.IsDefined(grant.CredentialKind))
        {
            throw new ArgumentException("Unknown credential kind.", nameof(grant));
        }

        if (grant.InstallationId < 0)
        {
            throw new ArgumentException("The installation id cannot be negative.", nameof(grant));
        }

        ArgumentNullException.ThrowIfNull(grant.Repositories);
        ArgumentNullException.ThrowIfNull(grant.Permissions);
        foreach (var repo in grant.Repositories)
        {
            if (string.IsNullOrWhiteSpace(repo) || repo.Contains('/', StringComparison.Ordinal))
            {
                throw new ArgumentException("Repositories are bare names (no owner, no slash).", nameof(grant));
            }
        }

        foreach (var (name, level) in grant.Permissions)
        {
            if (string.IsNullOrWhiteSpace(name) || Array.IndexOf(_levels, level) < 0)
            {
                throw new ArgumentException("A permission level is read, write or admin.", nameof(grant));
            }
        }
    }

    internal static string KindToText(CredentialKind kind) => kind.ToString().ToLowerInvariant();

    /// <summary>Reads a stored kind. Unknown or owner-class text throws, so a bad row refuses the lease instead of granting.</summary>
    internal static CredentialKind KindFromText(string text) =>
        Enum.TryParse<CredentialKind>(text, ignoreCase: true, out var kind) && Enum.IsDefined(kind) && kind != CredentialKind.Owner
            ? kind
            : throw new InvalidOperationException("The stored grant has a credential kind that cannot be leased.");

    internal static string WriteRepositories(IEnumerable<string> repositories)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartArray();
            foreach (var repo in repositories.Order(StringComparer.Ordinal))
            {
                w.WriteStringValue(repo);
            }

            w.WriteEndArray();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    internal static string WritePermissions(IReadOnlyDictionary<string, string> permissions)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            foreach (var (name, level) in permissions.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                w.WriteString(name, level);
            }

            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    internal static string[] ReadRepositories(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return [.. doc.RootElement.EnumerateArray().Select(e => e.GetString() ?? throw new InvalidOperationException("A stored repository is null."))];
    }

    internal static Dictionary<string, string> ReadPermissions(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in doc.RootElement.EnumerateObject())
        {
            result[p.Name] = p.Value.GetString() ?? throw new InvalidOperationException("A stored permission level is null.");
        }

        return result;
    }

    private static void RequireApproval(Guid approvalId)
    {
        if (approvalId == Guid.Empty)
        {
            throw new ArgumentException("A grant change needs the id of the owner approval behind it.", nameof(approvalId));
        }
    }

    private static async Task LockAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string agentId, string service, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended($1, 0))", conn, tx);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = "broker_agent_grant:" + agentId + "\n" + service });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<bool> RetireAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, string agentId, string service, DateTimeOffset at, Guid approvalId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(_retire, conn, tx);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = agentId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = service });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = at });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = approvalId });
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
    }

    private static AuditEntry Entry(DateTimeOffset at, string kind, string agentId, string service, Guid approvalId, string? credentialKind)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("agent", agentId);
            w.WriteString("service", service);
            w.WriteString("approval", approvalId.ToString("D"));
            if (credentialKind is not null)
            {
                w.WriteString("credential_kind", credentialKind);
            }

            w.WriteEndObject();
        }

        return new AuditEntry(at, AuditActor, kind, Encoding.UTF8.GetString(stream.ToArray()));
    }
}
