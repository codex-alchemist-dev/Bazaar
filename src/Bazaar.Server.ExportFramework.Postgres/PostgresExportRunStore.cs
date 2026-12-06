using System.Buffers;
using System.Text;
using System.Text.Json;
using Cdax.Core;
using Npgsql;

namespace Bazaar.Server.ExportFramework.Postgres;

/// <summary>
/// Durable <see cref="IExportRunStore"/> over <c>export_run</c> (migration <c>export_framework/0001_export_run.sql</c>, doc 76 section 5.4).
/// Rows are history and are never deleted. The files column holds <c>[{path, sha256, bytes}]</c> as the doc shows, plus a
/// <c>media_type</c> key so a read returns the same <see cref="ExportFileRef"/> a write took. Timestamps are kept to the microsecond,
/// which is what the database stores, and are read back as UTC.
/// </summary>
public sealed class PostgresExportRunStore(NpgsqlDataSource dataSource) : IExportRunStore
{
    private const string _defaultMediaType = "application/octet-stream";
    private const string _columns =
        "run_id, provider_id, format_ver, requester, scope_kind, scope_id, state, files::text, token_id, started_at, finished_at, error_code";
    private const string _upsert =
        "INSERT INTO export_run (run_id, provider_id, format_ver, requester, scope_kind, scope_id, state, files, token_id, started_at, finished_at, error_code) " +
        "VALUES ($1, $2, $3, $4, $5, $6, $7, $8::jsonb, $9, $10, $11, $12) " +
        "ON CONFLICT (run_id) DO UPDATE SET provider_id = EXCLUDED.provider_id, format_ver = EXCLUDED.format_ver, requester = EXCLUDED.requester, " +
        "scope_kind = EXCLUDED.scope_kind, scope_id = EXCLUDED.scope_id, state = EXCLUDED.state, files = EXCLUDED.files, " +
        "token_id = EXCLUDED.token_id, started_at = EXCLUDED.started_at, finished_at = EXCLUDED.finished_at, error_code = EXCLUDED.error_code";
    private const string _get = "SELECT " + _columns + " FROM export_run WHERE run_id = $1";
    private const string _byRequester =
        "SELECT " + _columns + " FROM export_run WHERE requester = $1 ORDER BY started_at DESC, run_id LIMIT $2";
    private const string _finishedBefore =
        "SELECT " + _columns + " FROM export_run WHERE state = 'complete' AND finished_at < $1 ORDER BY finished_at, run_id";

    /// <inheritdoc />
    public async ValueTask SaveAsync(ExportRunRecord run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        await using var cmd = dataSource.CreateCommand(_upsert);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = run.RunId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = run.ProviderId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = run.FormatVersion });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = run.Requester.ToString() });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = run.ScopeKind });
        cmd.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = run.ScopeId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = StateName(run.State) });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = FilesJson(run.Files) });
        cmd.Parameters.Add(new NpgsqlParameter<Guid?> { TypedValue = run.TokenId });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = Micros(run.StartedAt) });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset?> { TypedValue = run.FinishedAt is { } at ? Micros(at) : null });
        cmd.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = run.ErrorCode });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <inheritdoc />
    public async ValueTask<ExportRunRecord?> GetAsync(Guid runId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_get);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = runId });
        var runs = await ReadAsync(cmd, ct);
        return runs.Count == 0 ? null : runs[0];
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ExportRunRecord>> ListByRequesterAsync(Principal requester, int limit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(requester);
        if (limit <= 0)
        {
            return [];
        }

        await using var cmd = dataSource.CreateCommand(_byRequester);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = requester.ToString() });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = limit });
        return await ReadAsync(cmd, ct);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ExportRunRecord>> ListFinishedBeforeAsync(DateTimeOffset cutoff, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_finishedBefore);
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = cutoff.ToUniversalTime() });
        return await ReadAsync(cmd, ct);
    }

    private static async Task<List<ExportRunRecord>> ReadAsync(NpgsqlCommand cmd, CancellationToken ct)
    {
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var runs = new List<ExportRunRecord>();
        while (await reader.ReadAsync(ct))
        {
            runs.Add(new ExportRunRecord(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetString(2),
                Principal.Parse(reader.GetString(3)),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                ParseState(reader.GetString(6)),
                ParseFiles(reader.GetString(7)),
                reader.IsDBNull(8) ? null : reader.GetGuid(8),
                reader.GetFieldValue<DateTimeOffset>(9),
                reader.IsDBNull(10) ? null : reader.GetFieldValue<DateTimeOffset>(10),
                reader.IsDBNull(11) ? null : reader.GetString(11)));
        }

        return runs;
    }

    /// <summary>Truncates to the microsecond and to UTC, which timestamptz requires, so a read returns what a write stored.</summary>
    internal static DateTimeOffset Micros(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - utc.Ticks % 10, TimeSpan.Zero);
    }

    /// <summary>Writes the file list as JSON. The writer escapes paths, so no path is pasted into the text.</summary>
    internal static string FilesJson(IReadOnlyList<ExportFileRef> files)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            foreach (var file in files)
            {
                writer.WriteStartObject();
                writer.WriteString("path", file.Path);
                writer.WriteString("sha256", file.Sha256);
                writer.WriteNumber("bytes", file.Bytes);
                writer.WriteString("media_type", file.MediaType);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    internal static List<ExportFileRef> ParseFiles(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var files = new List<ExportFileRef>();
        foreach (var element in doc.RootElement.EnumerateArray())
        {
            var media = element.TryGetProperty("media_type", out var m) ? m.GetString() : null;
            files.Add(new ExportFileRef(
                element.GetProperty("path").GetString() ?? throw new InvalidDataException("Export file entry without a path."),
                media ?? _defaultMediaType,
                element.GetProperty("bytes").GetInt64(),
                element.GetProperty("sha256").GetString() ?? throw new InvalidDataException("Export file entry without a digest.")));
        }

        return files;
    }

    private static string StateName(ExportRunState state) => state switch
    {
        ExportRunState.Queued => "queued",
        ExportRunState.Running => "running",
        ExportRunState.Complete => "complete",
        ExportRunState.Failed => "failed",
        ExportRunState.Incomplete => "incomplete",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "No stored name for this run state."),
    };

    private static ExportRunState ParseState(string name) => name switch
    {
        "queued" => ExportRunState.Queued,
        "running" => ExportRunState.Running,
        "complete" => ExportRunState.Complete,
        "failed" => ExportRunState.Failed,
        "incomplete" => ExportRunState.Incomplete,
        _ => throw new InvalidDataException("Unknown export run state '" + name + "'."),
    };
}
