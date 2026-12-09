using System.Text;
using System.Text.Json;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.ColumnSeal.Postgres;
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
/// <remarks>
/// <c>repositories</c> is sealed (doc 63 section 9, class C; migration credential_broker/0004): a written row holds the JSON array as AES-256-GCM
/// ciphertext and leaves the plain column NULL, and a row from before that migration reads as plain until the privileged backfill seals it. The seal
/// is bound to the grant id and the agent, so a moved row fails closed. SQL never filters on the column (the lookup is by agent and service), so no
/// blind index is needed: the repository check runs in C# on the opened row.
/// </remarks>
public sealed class PostgresAgentGrantStore(NpgsqlDataSource dataSource, ITransactionalAuditLog audit, IColumnSealer sealer, TimeProvider? timeProvider = null)
    : IAgentGrantSource, IAgentGrantAdmin
{
    internal const string AuditActor = "credential-broker";
    internal const string GrantedKind = "credential.grant.written";
    internal const string RevokedKind = "credential.grant.revoked";

    private const string _select =
        "SELECT credential_kind, installation_id, repositories::text, permissions::text, grant_id, repositories_ct, repositories_nonce, repositories_key_id " +
        "FROM broker_agent_grant " +
        "WHERE agent_id = $1 AND service = $2 AND revoked_at IS NULL";
    private const string _retire =
        "UPDATE broker_agent_grant SET revoked_at = $3, revoked_approval = $4 WHERE agent_id = $1 AND service = $2 AND revoked_at IS NULL";
    private const string _insert =
        "INSERT INTO broker_agent_grant (grant_id, agent_id, service, credential_kind, installation_id, repositories, permissions, granted_at, granted_approval, " +
        "repositories_ct, repositories_nonce, repositories_key_id) " +
        "VALUES ($1, $2, $3, $4, $5, NULL, $7::jsonb, $8, $9, $6, $10, $11)";

    /// <summary>The seal context of a repository list: bound to the table, column, the grant id and the agent, so a value cannot be moved.</summary>
    public static ColumnSealContext ContextFor(Guid grantId, string agentId) =>
        new("broker_agent_grant", "repositories", grantId.ToString("D"), "broker_agent_grant:" + agentId);

    /// <summary>How the privileged backfill seals lists written before migration credential_broker/0004. The key is the uuid <c>grant_id</c>, so it is a composite spec of one column.</summary>
    public static CompositeColumnBackfillSpec BackfillSpec { get; } = new(
        "broker_agent_grant", ["grant_id"], "repositories", "repositories_ct", "repositories_nonce", "repositories_key_id",
        ["agent_id"],
        (key, extras) => new ColumnSealContext("broker_agent_grant", "repositories", key[0], "broker_agent_grant:" + extras[0]));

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
        string repositoriesJson;
        if (reader.IsDBNull(5))
        {
            // A row from before the seal migration, until the backfill seals it.
            repositoriesJson = reader.GetString(2);
        }
        else
        {
            var value = new SealedColumnValue(reader.GetFieldValue<byte[]>(5), reader.GetFieldValue<byte[]>(6), reader.GetGuid(7));
            repositoriesJson = Encoding.UTF8.GetString(await sealer.OpenAsync(value, ContextFor(reader.GetGuid(4), agentId), ct).ConfigureAwait(false));
        }

        return new AgentGrant(kind, reader.GetInt64(1), ReadRepositories(repositoriesJson), ReadPermissions(reader.GetString(3)));
    }

    /// <inheritdoc />
    public async Task<Guid> GrantAsync(string agentId, string service, AgentGrant grant, Guid approvalId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(service);
        ArgumentNullException.ThrowIfNull(grant);
        Validate(grant, approvalId);
        var now = _time.GetUtcNow();
        var kind = KindToText(grant.CredentialKind);
        var grantId = Guid.NewGuid();
        var sealedRepositories = await sealer.SealAsync(
            Encoding.UTF8.GetBytes(WriteRepositories(grant.Repositories)), ContextFor(grantId, agentId), ct).ConfigureAwait(false);

        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await LockAsync(conn, tx, agentId, service, ct).ConfigureAwait(false);
        await RetireAsync(conn, tx, agentId, service, now, approvalId, ct).ConfigureAwait(false);
        await using (var cmd = new NpgsqlCommand(_insert, conn, tx))
        {
            cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = grantId });
            cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = agentId });
            cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = service });
            cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = kind });
            cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = grant.InstallationId });
            cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = sealedRepositories.Ciphertext.ToArray() });
            cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = WritePermissions(grant.Permissions) });
            cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
            cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = approvalId });
            cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = sealedRepositories.Nonce.ToArray() });
            cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = sealedRepositories.KeyId });
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await audit.AppendInTransactionAsync(conn, tx, Entry(now, GrantedKind, agentId, service, approvalId, kind), ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return grantId;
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
        AgentGrantValidation.Check(grant);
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
