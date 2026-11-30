using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Cdax.Core;
using Npgsql;

namespace Bazaar.Server.Narrative.Postgres;

/// <summary>
/// The Postgres <see cref="INarrativeStore"/> over <c>narrative_event</c> (migration <c>narrative/0001_event.sql</c>, doc 76 section 8.4).
/// Append-only: this class issues INSERT and SELECT and nothing else, so no line is ever updated or deleted by the module (erasure is a
/// tombstone flow owned by the erasure module). An event id that already exists is refused, never replaced; a correction is a new event.
/// Lines of one subject are read in <c>occurred_at</c> order, then physical (append) order, which is stable because rows are never updated.
/// </summary>
public sealed class PostgresNarrativeStore(NpgsqlDataSource dataSource) : INarrativeStore
{
    private const string _insert =
        "INSERT INTO narrative_event (event_id, subject_kind, subject_id, stage, summary, detail, triggered_by, occurred_at, links) " +
        "VALUES ($1, $2, $3, $4, $5, $6::jsonb, $7, $8, $9::jsonb)";
    private const string _read =
        "SELECT event_id, stage, summary, detail::text, triggered_by, occurred_at, links::text FROM narrative_event " +
        "WHERE subject_kind = $1 AND subject_id = $2 ORDER BY occurred_at, ctid";

    /// <inheritdoc />
    public async ValueTask AppendAsync(NarrativeEvent evt, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(evt);
        await using var cmd = dataSource.CreateCommand(_insert);
        cmd.Parameters.Add(P(evt.EventId));
        cmd.Parameters.Add(P(evt.SubjectKind));
        cmd.Parameters.Add(P(evt.SubjectId));
        cmd.Parameters.Add(P(evt.Stage));
        cmd.Parameters.Add(P(evt.Summary));
        cmd.Parameters.Add(P(WriteDetail(evt.Detail)));
        cmd.Parameters.Add(P(evt.TriggeredBy.ToString()));
        cmd.Parameters.Add(P(evt.OccurredAt.ToUniversalTime()));
        cmd.Parameters.Add(P(WriteLinks(evt.Links)));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<NarrativeEvent> ReadAsync(string subjectKind, string subjectId, [EnumeratorCancellation] CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_read);
        cmd.Parameters.Add(P(subjectKind));
        cmd.Parameters.Add(P(subjectId));
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            yield return new NarrativeEvent(
                reader.GetGuid(0), subjectKind, subjectId, reader.GetString(1), reader.GetString(2), ReadDetail(reader.GetString(3)),
                Principal.Parse(reader.GetString(4)), reader.GetFieldValue<DateTimeOffset>(5), ReadLinks(reader.GetString(6)));
        }
    }

    private static NpgsqlParameter<T> P<T>(T value) => new NpgsqlParameter<T> { TypedValue = value };

    private static string WriteDetail(IReadOnlyDictionary<string, string> detail)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var (key, value) in detail.OrderBy(d => d.Key, StringComparer.Ordinal))
            {
                writer.WriteString(key, value);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static Dictionary<string, string> ReadDetail(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var detail = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in doc.RootElement.EnumerateObject())
        {
            detail[property.Name] = property.Value.GetString() ?? string.Empty;
        }

        return detail;
    }

    /// <summary>Writes only the links the line has. A link is a reference, never a copy.</summary>
    private static string WriteLinks(NarrativeLinks links)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            if (links.GcSeq is { } gc)
            {
                writer.WriteNumber("gc_seq", gc);
            }

            if (links.AuditSeq is { } audit)
            {
                writer.WriteNumber("audit_seq", audit);
            }

            if (links.CommitSha is { } sha)
            {
                writer.WriteString("commit_sha", sha);
            }

            if (links.ReimportSession is { } session)
            {
                writer.WriteString("reimport_session", session);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static NarrativeLinks ReadLinks(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        return new NarrativeLinks(
            root.TryGetProperty("gc_seq", out var gc) ? gc.GetInt64() : null,
            root.TryGetProperty("audit_seq", out var audit) ? audit.GetInt64() : null,
            root.TryGetProperty("commit_sha", out var sha) ? sha.GetString() : null,
            root.TryGetProperty("reimport_session", out var session) ? session.GetGuid() : null);
    }
}
