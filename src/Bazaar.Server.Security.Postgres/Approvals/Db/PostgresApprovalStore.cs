using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.ColumnSeal.Postgres;
using Bazaar.Server.Security.Taint;
using Npgsql;

namespace Bazaar.Server.Security.Approvals.Db;

/// <summary>
/// Reads and writes the <c>approval</c> table (migration 0011, doc 15). The service decides what changes; this class
/// stores rows and makes every status change a compare-and-set. Works under the runtime role (<c>bazaar_app</c>): it
/// needs INSERT, SELECT and UPDATE, never DELETE.
/// </summary>
/// <remarks>
/// <c>payload</c> and <c>target</c> are sealed (doc 63 section 9, class A; migration approval/0001): a written row holds them as
/// AES-256-GCM ciphertext and leaves the plain columns NULL, and a row from before that migration reads as plain text until the
/// privileged backfill seals it. The seal is bound to the approval id and the asking agent, so a moved row fails closed. The
/// <paramref name="sealer"/> may be null only for a read-only listing process that holds no key (the Kodo TUI): it cannot write, and a
/// sealed payload or target reads as a marker instead of text.
/// </remarks>
public sealed class PostgresApprovalStore(NpgsqlDataSource dataSource, IColumnSealer? sealer) : IApprovalStore, IPendingApprovalLister, IGrantedApprovalReader, IApprovalGrantLookup
{
    /// <summary>What a read-only store without a key returns in place of a sealed payload.</summary>
    public const string SealedPayloadMarker = "{}";

    /// <summary>What a read-only store without a key returns in place of a sealed target.</summary>
    public const string SealedTargetMarker = "[sealed]";

    private const string _columns =
        "id, agent_id, session_id, tool, target, args_hash, payload::text, taint_sources::text, status, requested_at, " +
        "expires_at, decided_by, device_id, decided_at, signature, consumed_at, " +
        "payload_ct, payload_nonce, payload_key_id, target_ct, target_nonce, target_key_id, gc_id, note";

    /// <summary>The seal context of a payload or target: bound to the table, column, the approval id and the asking agent, so a value cannot be moved.</summary>
    public static ColumnSealContext ContextFor(string column, Guid id, string agentId) =>
        new("approval", column, id.ToString("D"), "approval:" + agentId);

    /// <summary>How the privileged backfill seals payloads written before migration approval/0001. The key is the uuid <c>id</c>, so it is a composite spec of one column.</summary>
    public static CompositeColumnBackfillSpec PayloadBackfillSpec { get; } = new(
        "approval", ["id"], "payload", "payload_ct", "payload_nonce", "payload_key_id",
        ["agent_id"],
        (key, extras) => new ColumnSealContext("approval", "payload", key[0], "approval:" + extras[0]));

    /// <summary>How the privileged backfill seals targets written before migration approval/0001.</summary>
    public static CompositeColumnBackfillSpec TargetBackfillSpec { get; } = new(
        "approval", ["id"], "target", "target_ct", "target_nonce", "target_key_id",
        ["agent_id"],
        (key, extras) => new ColumnSealContext("approval", "target", key[0], "approval:" + extras[0]));

    /// <inheritdoc />
    public async Task InsertAsync(ApprovalRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var cmd = dataSource.CreateCommand(
            "INSERT INTO approval (id, agent_id, session_id, tool, target, args_hash, payload, taint_sources, status, " +
            "requested_at, expires_at, decided_by, device_id, decided_at, signature, consumed_at, " +
            "payload_ct, payload_nonce, payload_key_id, target_ct, target_nonce, target_key_id, gc_id, note) " +
            "VALUES ($1, $2, $3, $4, $5, $6, CAST($7 AS jsonb), CAST($8 AS jsonb), $9, $10, $11, $12, $13, $14, $15, $16, $17, $18, $19, $20, $21, $22, $23, $24)");
        await AddParametersAsync(cmd, request, ToSql(request.Status), ct).ConfigureAwait(false);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ApprovalRequest?> GetAsync(Guid id, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand($"SELECT {_columns} FROM approval WHERE id = $1");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? await MapAsync(reader, ct).ConfigureAwait(false) : null;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ApprovalRequest>> ListPendingAsync(DateTimeOffset now, int limit, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand(
            $"SELECT {_columns} FROM approval WHERE status = 'pending' AND expires_at > $1 ORDER BY requested_at DESC LIMIT $2");
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = TruncateToMicroseconds(now) });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = Math.Max(limit, 0) });
        var rows = new List<ApprovalRequest>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(await MapAsync(reader, ct).ConfigureAwait(false));
        }

        return rows;
    }

    /// <inheritdoc />
    public async ValueTask<ApprovalRequest?> FindAsync(string agentId, string tool, byte[] argsHash, ApprovalStatus status, DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        ArgumentNullException.ThrowIfNull(argsHash);
        await using var cmd = dataSource.CreateCommand(
            $"SELECT {_columns} FROM approval WHERE agent_id = $1 AND tool = $2 AND args_hash = $3 AND status = $4 AND expires_at > $5 " +
            "ORDER BY requested_at DESC LIMIT 1");
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = agentId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = tool });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = argsHash });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = ToSql(status) });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = TruncateToMicroseconds(now) });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? await MapAsync(reader, ct).ConfigureAwait(false) : null;
    }

    /// <inheritdoc />
    /// <remarks>Reads only the tool and the expiry, so it never touches the sealed payload or target columns.</remarks>
    public async ValueTask<IReadOnlyList<GrantedApproval>> ListGrantedAsync(
        string agentId, IReadOnlyCollection<Guid> sessionIds, DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        ArgumentNullException.ThrowIfNull(sessionIds);
        if (sessionIds.Count == 0)
        {
            return [];
        }

        await using var cmd = dataSource.CreateCommand(
            "SELECT tool, expires_at FROM approval WHERE agent_id = $1 AND session_id = ANY($2) AND status = 'approved' " +
            "AND consumed_at IS NULL AND expires_at > $3 ORDER BY expires_at");
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = agentId });
        cmd.Parameters.Add(new NpgsqlParameter<Guid[]> { TypedValue = sessionIds.ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = TruncateToMicroseconds(now) });
        var rows = new List<GrantedApproval>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new GrantedApproval(reader.GetString(0), reader.GetFieldValue<DateTimeOffset>(1)));
        }

        return rows;
    }

    /// <inheritdoc />
    /// <remarks>
    /// One UPDATE with the expected status in its WHERE clause. Postgres re-checks the WHERE after a concurrent update
    /// commits, so when several callers race from the same status, exactly one sees a changed row.
    /// </remarks>
    public async Task<bool> TryReplaceAsync(Guid id, ApprovalStatus expected, ApprovalRequest updated, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(updated);
        if (updated.Id != id)
        {
            return false;
        }

        await using var cmd = dataSource.CreateCommand(
            "UPDATE approval SET agent_id = $2, session_id = $3, tool = $4, target = $5, args_hash = $6, " +
            "payload = CAST($7 AS jsonb), taint_sources = CAST($8 AS jsonb), status = $9, requested_at = $10, " +
            "expires_at = $11, decided_by = $12, device_id = $13, decided_at = $14, signature = $15, consumed_at = $16, " +
            "payload_ct = $17, payload_nonce = $18, payload_key_id = $19, target_ct = $20, target_nonce = $21, target_key_id = $22, gc_id = $23, note = $24 " +
            "WHERE id = $1 AND status = $25");
        await AddParametersAsync(cmd, updated, ToSql(updated.Status), ct).ConfigureAwait(false);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = ToSql(expected) });
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    /// <summary>Binds one row to the INSERT/UPDATE parameter list ($1 id ... $16 consumed_at, $17 to $22 the sealed payload and target, $23 gc_id, $24 note).</summary>
    private async Task AddParametersAsync(NpgsqlCommand cmd, ApprovalRequest r, string status, CancellationToken ct)
    {
        var activeSealer = sealer ?? throw new InvalidOperationException("This approval store has no column sealer and is read-only.");
        var sealedPayload = await activeSealer.SealAsync(Encoding.UTF8.GetBytes(r.PayloadJson), ContextFor("payload", r.Id, r.AgentId), ct).ConfigureAwait(false);
        SealedColumnValue? sealedTarget = r.Target is null
            ? null
            : await activeSealer.SealAsync(Encoding.UTF8.GetBytes(r.Target), ContextFor("target", r.Id, r.AgentId), ct).ConfigureAwait(false);

        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = r.Id });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = r.AgentId });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = r.SessionId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = r.Tool });
        cmd.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = null });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = r.ArgsHash });
        cmd.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = null });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = SerializeTaint(r.TaintSources) });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = status });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = TruncateToMicroseconds(r.RequestedAt) });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = TruncateToMicroseconds(r.ExpiresAt) });
        cmd.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = r.DecidedBy });
        cmd.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = r.DeviceId });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset?> { TypedValue = r.DecidedAt is { } d ? TruncateToMicroseconds(d) : null });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]?> { TypedValue = r.Signature });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset?> { TypedValue = r.ConsumedAt is { } c ? TruncateToMicroseconds(c) : null });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]?> { TypedValue = sealedPayload.Ciphertext.ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]?> { TypedValue = sealedPayload.Nonce.ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter<Guid?> { TypedValue = sealedPayload.KeyId });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]?> { TypedValue = sealedTarget?.Ciphertext.ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]?> { TypedValue = sealedTarget?.Nonce.ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter<Guid?> { TypedValue = sealedTarget?.KeyId });
        cmd.Parameters.Add(new NpgsqlParameter<Guid?> { TypedValue = r.GcId });
        cmd.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = r.Note });
    }

    private async Task<ApprovalRequest> MapAsync(NpgsqlDataReader reader, CancellationToken ct)
    {
        var id = reader.GetFieldValue<Guid>(0);
        var agentId = reader.GetString(1);
        string payload;
        if (reader.IsDBNull(16))
        {
            // A row from before the seal migration, until the backfill seals it.
            payload = reader.GetString(6);
        }
        else if (sealer is null)
        {
            payload = SealedPayloadMarker;
        }
        else
        {
            var value = new SealedColumnValue(reader.GetFieldValue<byte[]>(16), reader.GetFieldValue<byte[]>(17), reader.GetGuid(18));
            payload = Encoding.UTF8.GetString(await sealer.OpenAsync(value, ContextFor("payload", id, agentId), ct).ConfigureAwait(false));
        }

        string? target;
        if (reader.IsDBNull(19))
        {
            target = reader.IsDBNull(4) ? null : reader.GetString(4);
        }
        else if (sealer is null)
        {
            target = SealedTargetMarker;
        }
        else
        {
            var value = new SealedColumnValue(reader.GetFieldValue<byte[]>(19), reader.GetFieldValue<byte[]>(20), reader.GetGuid(21));
            target = Encoding.UTF8.GetString(await sealer.OpenAsync(value, ContextFor("target", id, agentId), ct).ConfigureAwait(false));
        }

        return Map(reader, payload, target);
    }

    private static ApprovalRequest Map(NpgsqlDataReader reader, string payload, string? target) => new(
        Id: reader.GetFieldValue<Guid>(0),
        AgentId: reader.GetString(1),
        SessionId: reader.GetFieldValue<Guid>(2),
        Tool: reader.GetString(3),
        Target: target,
        ArgsHash: reader.GetFieldValue<byte[]>(5),
        PayloadJson: payload,
        TaintSources: DeserializeTaint(reader.GetString(7)),
        Status: FromSql(reader.GetString(8)),
        RequestedAt: reader.GetFieldValue<DateTimeOffset>(9),
        ExpiresAt: reader.GetFieldValue<DateTimeOffset>(10),
        DecidedBy: reader.IsDBNull(11) ? null : reader.GetString(11),
        DeviceId: reader.IsDBNull(12) ? null : reader.GetString(12),
        DecidedAt: reader.IsDBNull(13) ? null : reader.GetFieldValue<DateTimeOffset>(13),
        Signature: reader.IsDBNull(14) ? null : reader.GetFieldValue<byte[]>(14),
        ConsumedAt: reader.IsDBNull(15) ? null : reader.GetFieldValue<DateTimeOffset>(15),
        GcId: reader.IsDBNull(22) ? null : reader.GetFieldValue<Guid>(22),
        Note: reader.IsDBNull(23) ? null : reader.GetString(23));

    /// <summary>Status to the text stored in the <c>status</c> column (CHECK list in migration 0011).</summary>
    private static string ToSql(ApprovalStatus status) => status switch
    {
        ApprovalStatus.Pending => "pending",
        ApprovalStatus.Approved => "approved",
        ApprovalStatus.Denied => "denied",
        ApprovalStatus.Expired => "expired",
        ApprovalStatus.Consumed => "consumed",
        ApprovalStatus.Revoked => "revoked",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown approval status."),
    };

    private static ApprovalStatus FromSql(string value) => value switch
    {
        "pending" => ApprovalStatus.Pending,
        "approved" => ApprovalStatus.Approved,
        "denied" => ApprovalStatus.Denied,
        "expired" => ApprovalStatus.Expired,
        "consumed" => ApprovalStatus.Consumed,
        "revoked" => ApprovalStatus.Revoked,
        _ => throw new InvalidOperationException($"Approval row has unknown status '{value}'."),
    };

    private static string SerializeTaint(ImmutableArray<TaintSource> sources)
    {
        var rows = new TaintSourceRow[sources.Length];
        for (var i = 0; i < sources.Length; i++)
        {
            var s = sources[i];
            rows[i] = new TaintSourceRow(s.SourceId, s.Trust.ToString(), s.Raised.ToString());
        }

        return JsonSerializer.Serialize(rows, ApprovalJsonContext.Default.TaintSourceRowArray);
    }

    private static ImmutableArray<TaintSource> DeserializeTaint(string json)
    {
        var rows = JsonSerializer.Deserialize(json, ApprovalJsonContext.Default.TaintSourceRowArray)
            ?? throw new InvalidOperationException("Approval taint_sources is not a JSON array.");

        var builder = ImmutableArray.CreateBuilder<TaintSource>(rows.Length);
        foreach (var row in rows)
        {
            builder.Add(new TaintSource(
                row.SourceId,
                Enum.Parse<ContentTrust>(row.Trust, ignoreCase: false),
                Enum.Parse<TaintState>(row.Raised, ignoreCase: false)));
        }

        return builder.MoveToImmutable();
    }

    /// <summary>Converts to UTC and drops sub-microsecond ticks, the precision Postgres stores.</summary>
    private static DateTimeOffset TruncateToMicroseconds(DateTimeOffset ts)
    {
        var utc = ts.ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - utc.Ticks % 10, TimeSpan.Zero);
    }
}

/// <summary>One element of the <c>taint_sources</c> JSON array (camelCase keys). Enums are stored by name.</summary>
internal sealed record TaintSourceRow(Guid SourceId, string Trust, string Raised);

/// <summary>Source-generated JSON for <see cref="TaintSourceRow"/>; no reflection on the read or write path.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = false)]
[JsonSerializable(typeof(TaintSourceRow[]))]
internal sealed partial class ApprovalJsonContext : JsonSerializerContext
{
}
