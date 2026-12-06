using System.Text;
using System.Text.Json;
using Bazaar.Server.Security.Audit;
using Cdax.Core;
using Npgsql;

namespace Bazaar.Server.ResourceLedger.Postgres;

/// <summary>One audit entry waiting to be written after the transaction commits.</summary>
internal sealed record PendingAudit(Principal Actor, string Kind, Action<Utf8JsonWriter> Fields);

/// <summary>What a transaction decided that must happen after it commits: audit entries and holder notifications.</summary>
internal sealed class Effects
{
    public List<PendingAudit> Audits { get; } = [];

    public List<Lease> Ended { get; } = [];

    public void Clear()
    {
        Audits.Clear();
        Ended.Clear();
    }
}

/// <summary>Writes audit entries. A missing log writes nothing.</summary>
internal sealed class PgLedgerAudit(IAuditLog? log, TimeProvider clock)
{
    public static Principal SystemActor { get; } = Principal.System("resource-ledger");

    public async Task WriteAsync(PendingAudit entry, CancellationToken ct)
    {
        if (log is null)
        {
            return;
        }

        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            entry.Fields(w);
            w.WriteEndObject();
        }

        await log.AppendAsync(new AuditEntry(clock.GetUtcNow(), entry.Actor.ToString(), entry.Kind, Encoding.UTF8.GetString(stream.ToArray())), ct).ConfigureAwait(false);
    }
}

/// <summary>SQL text, row mapping and small helpers shared by the ledger's operations.</summary>
internal static class LedgerSql
{
    /// <summary>Lease columns in a fixed order; <see cref="ReadLease"/> reads them. The TTL column is last and optional.</summary>
    public const string LeaseColumns = "l.lease_id, l.kind, l.device_key, l.units, l.holder, l.state, l.fence, l.granted_at, l.expires_at, l.end_reason";

    public const string LeaseWithTtl =
        "SELECT " + LeaseColumns + ", t.ttl_ms FROM resource_lease l LEFT JOIN resource_lease_ttl t ON t.lease_id = l.lease_id ";

    public const string ReturningLease = " RETURNING lease_id, kind, device_key, units, holder, state, fence, granted_at, expires_at, end_reason";

    public const string HoldingStates = "('active', 'unconfirmed')";

    public const string UniqueViolation = "23505";

    public static NpgsqlParameter<T> P<T>(T value) => new() { TypedValue = value };

    public static NpgsqlCommand Command(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, params NpgsqlParameter[] parameters)
    {
        var cmd = new NpgsqlCommand(sql, conn, tx);
        foreach (var p in parameters)
        {
            cmd.Parameters.Add(p);
        }

        return cmd;
    }

    public static Lease ReadLease(NpgsqlDataReader r)
    {
        var kind = PoolId.ParseKind(r.GetString(1)) ?? throw new InvalidOperationException("A stored lease names an unknown resource kind.");
        return new Lease(
            r.GetGuid(0), new PoolId(kind, r.GetString(2)), r.GetInt64(3), Principal.Parse(r.GetString(4)), r.GetInt64(6),
            r.GetFieldValue<DateTimeOffset>(7), r.GetFieldValue<DateTimeOffset>(8), StateOf(r.GetString(5)), r.IsDBNull(9) ? null : r.GetString(9));
    }

    public static LeaseState StateOf(string text) => text switch
    {
        "active" => LeaseState.Active,
        "unconfirmed" => LeaseState.Unconfirmed,
        "released" => LeaseState.Released,
        "expired" or "lapsed" => LeaseState.Expired,
        "force_released" => LeaseState.ForceReleased,
        _ => throw new InvalidOperationException("A stored lease has an unknown state '" + text + "'."),
    };

    public static string Name(LeaseState state) => state switch
    {
        LeaseState.Active => "active",
        LeaseState.Unconfirmed => "unconfirmed",
        LeaseState.Released => "released",
        LeaseState.Expired => "expired",
        LeaseState.ForceReleased => "force_released",
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };

    public static DateTimeOffset Micros(DateTimeOffset value) => new(value.UtcTicks - (value.UtcTicks % 10), TimeSpan.Zero);

    public static long LimitOf(long capacity, decimal overcommit) => (long)Math.Floor(capacity * overcommit);
}
