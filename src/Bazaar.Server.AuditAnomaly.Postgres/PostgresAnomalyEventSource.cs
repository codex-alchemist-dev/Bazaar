using System.Text.Json;
using Npgsql;

namespace Bazaar.Server.AuditAnomaly.Postgres;

/// <summary>
/// <see cref="IAnomalyEventSource"/> over the <c>audit_log</c> table the Tabula chain writes (doc 48 section 5.6, host adapters,
/// PROPOSED). Read-only. Only <c>data.read</c> rows are mapped: <c>canary.hit</c> and <c>approval.requested</c> are not audit kinds
/// yet, so they give no events. A row whose payload is not the 5.1 shape is skipped, never guessed at. The window is capped, so a
/// long gap cannot read the whole log in one call.
/// </summary>
public sealed class PostgresAnomalyEventSource(NpgsqlDataSource dataSource, int maxRows = PostgresAnomalyEventSource.DefaultMaxRows) : IAnomalyEventSource
{
    public const int DefaultMaxRows = 100_000;

    public async Task<IReadOnlyList<AnomalyEvent>> ReadAsync(DateTimeOffset after, DateTimeOffset upTo, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "SELECT ts, payload::text FROM audit_log WHERE kind = $1 AND ts > $2 AND ts <= $3 ORDER BY seq LIMIT $4");
        cmd.Parameters.AddWithValue(AnomalyEventKinds.DataRead);
        cmd.Parameters.AddWithValue(after);
        cmd.Parameters.AddWithValue(upTo);
        cmd.Parameters.AddWithValue(maxRows);
        var events = new List<AnomalyEvent>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (Map(reader.GetFieldValue<DateTimeOffset>(0), reader.GetString(1)) is { } mapped)
                events.Add(mapped);
        }

        return events;
    }

    internal static AnomalyEvent? Map(DateTimeOffset ts, string payload)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Text(root, "principal") is not { } principal || Text(root, "object_type") is not { } type)
                return null;
            var count = root.TryGetProperty("result_count", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt64(out var n) && n >= 0 ? n : 1;
            return new AnomalyEvent(ts, AnomalyEventKinds.DataRead, principal, Text(root, "session"), type, Text(root, "object_id"), count);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
