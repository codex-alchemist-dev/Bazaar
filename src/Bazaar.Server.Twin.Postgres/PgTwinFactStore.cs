using System.Buffers;
using System.Text;
using System.Text.Json;
using Bazaar.Server.Twin.Prose;
using Npgsql;

namespace Bazaar.Server.Twin.Postgres;

/// <summary>The Digital Twin fact index in Postgres (<c>twin_facts</c>, migration components/twin/0001).</summary>
public sealed class PgTwinFactStore(NpgsqlDataSource dataSource) : ITwinFactStore
{
    private const string _upsertSql =
        """
        INSERT INTO twin_facts (project_id, kind, subject, fact_id, value, confidence, status, trust, origin_kind, source_refs, observed_at, extracted_at)
        VALUES (@project_id, @kind, @subject, @fact_id, @value, @confidence, @status, @trust, @origin_kind, @source_refs::jsonb, @observed_at, @extracted_at)
        ON CONFLICT (project_id, kind, subject) DO UPDATE SET
            fact_id = EXCLUDED.fact_id,
            value = EXCLUDED.value,
            confidence = EXCLUDED.confidence,
            status = EXCLUDED.status,
            trust = EXCLUDED.trust,
            origin_kind = EXCLUDED.origin_kind,
            source_refs = EXCLUDED.source_refs,
            observed_at = EXCLUDED.observed_at,
            extracted_at = EXCLUDED.extracted_at
        """;

    public async Task UpsertAsync(IReadOnlyList<TwinFactEntry> facts, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(facts);
        foreach (var fact in facts)
            ValidateIdentity(fact);
        if (facts.Count == 0)
            return;

        await using var connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        foreach (var fact in facts)
            await UpsertOneAsync(connection, transaction, fact, StatusText(fact.State), ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task ReplaceProjectAsync(string projectId, IReadOnlyList<TwinFactEntry> facts, CancellationToken ct)
    {
        ValidateText(projectId, nameof(projectId));
        ArgumentNullException.ThrowIfNull(facts);
        foreach (var fact in facts)
        {
            ValidateIdentity(fact);
            if (fact.ProjectId != projectId)
                throw new ArgumentException($"Fact {fact.FactId} belongs to project '{fact.ProjectId}', not '{projectId}'.", nameof(facts));
        }

        var kinds = facts.Select(f => f.Kind).ToArray();
        var subjects = facts.Select(f => f.Subject).ToArray();

        await using var connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        foreach (var fact in facts)
            await UpsertOneAsync(connection, transaction, fact, "active", ct).ConfigureAwait(false);

        await using (var supersede = new NpgsqlCommand(
            """
            UPDATE twin_facts SET status = 'superseded'
            WHERE project_id = @project_id
              AND status <> 'superseded'
              AND NOT EXISTS (
                  SELECT 1 FROM unnest(@kinds::text[], @subjects::text[]) AS produced(kind, subject)
                  WHERE produced.kind = twin_facts.kind AND produced.subject = twin_facts.subject)
            """,
            connection,
            transaction))
        {
            supersede.Parameters.AddWithValue("project_id", projectId);
            supersede.Parameters.AddWithValue("kinds", kinds);
            supersede.Parameters.AddWithValue("subjects", subjects);
            await supersede.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task MarkProjectStaleAsync(string projectId, CancellationToken ct)
    {
        ValidateText(projectId, nameof(projectId));

        await using var connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (var mark = new NpgsqlCommand(
            "UPDATE twin_facts SET status = 'stale' WHERE project_id = @project_id AND status = 'active'",
            connection,
            transaction))
        {
            mark.Parameters.AddWithValue("project_id", projectId);
            await mark.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TwinFactEntry>> ListAsync(string projectId, CancellationToken ct)
    {
        ValidateText(projectId, nameof(projectId));

        await using var cmd = dataSource.CreateCommand(
            """
            SELECT project_id, kind, subject, value, confidence, status, trust, origin_kind, source_refs::text, observed_at, extracted_at
            FROM twin_facts
            WHERE project_id = @project_id
            ORDER BY kind COLLATE "C", subject COLLATE "C"
            """);
        cmd.Parameters.AddWithValue("project_id", projectId);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var facts = new List<TwinFactEntry>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            facts.Add(new TwinFactEntry(
                ProjectId: reader.GetString(0),
                Kind: reader.GetString(1),
                Subject: reader.GetString(2),
                Value: reader.GetString(3),
                Confidence: reader.GetDouble(4),
                State: ParseState(reader.GetString(5)),
                Trust: (TwinTrust)reader.GetInt16(6),
                OriginKind: reader.GetString(7),
                SourceRefs: ParseSourceRefs(reader.GetString(8)),
                ObservedAt: reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9),
                ExtractedAt: reader.GetFieldValue<DateTimeOffset>(10)));
        }

        return facts;
    }

    public async Task<IReadOnlyList<string>> ListProjectsAsync(CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            """
            SELECT project_id FROM twin_facts GROUP BY project_id ORDER BY project_id COLLATE "C"
            """);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var projects = new List<string>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            projects.Add(reader.GetString(0));

        return projects;
    }

    private static async Task UpsertOneAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, TwinFactEntry fact, string status, CancellationToken ct)
    {
        await using var insert = new NpgsqlCommand(_upsertSql, connection, transaction);
        insert.Parameters.AddWithValue("project_id", fact.ProjectId);
        insert.Parameters.AddWithValue("kind", fact.Kind);
        insert.Parameters.AddWithValue("subject", fact.Subject);
        insert.Parameters.AddWithValue("fact_id", fact.FactId);
        insert.Parameters.AddWithValue("value", fact.Value);
        insert.Parameters.AddWithValue("confidence", fact.Confidence);
        insert.Parameters.AddWithValue("status", status);
        insert.Parameters.AddWithValue("trust", (short)fact.Trust);
        insert.Parameters.AddWithValue("origin_kind", fact.OriginKind);
        insert.Parameters.AddWithValue("source_refs", SerializeSourceRefs(fact.SourceRefs));
        insert.Parameters.AddWithValue("observed_at", (object?)fact.ObservedAt ?? DBNull.Value);
        insert.Parameters.AddWithValue("extracted_at", fact.ExtractedAt);
        await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static void ValidateIdentity(TwinFactEntry fact)
    {
        ArgumentNullException.ThrowIfNull(fact);
        ValidateText(fact.ProjectId, nameof(fact.ProjectId));
        ValidateText(fact.Kind, nameof(fact.Kind));
        ValidateText(fact.Subject, nameof(fact.Subject));
    }

    private static void ValidateText(string? value, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("Must not be blank.", paramName);
    }

    private static string StatusText(TwinFactState state) => state switch
    {
        TwinFactState.Active => "active",
        TwinFactState.Stale => "stale",
        TwinFactState.Superseded => "superseded",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown Twin fact state."),
    };

    private static TwinFactState ParseState(string status) => status switch
    {
        "active" => TwinFactState.Active,
        "stale" => TwinFactState.Stale,
        "superseded" => TwinFactState.Superseded,
        _ => throw new InvalidDataException($"Unknown twin_facts status '{status}'."),
    };

    /// <summary>Writes the source refs as a JSON array of <c>{"kind","ref","commit"}</c>, with commit null when absent.</summary>
    private static string SerializeSourceRefs(IReadOnlyList<TwinSourceRef> refs)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            foreach (var sourceRef in refs)
            {
                writer.WriteStartObject();
                writer.WriteString("kind", sourceRef.Kind);
                writer.WriteString("ref", sourceRef.Ref);
                if (sourceRef.Commit is null)
                    writer.WriteNull("commit");
                else
                    writer.WriteString("commit", sourceRef.Commit);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static List<TwinSourceRef> ParseSourceRefs(string json)
    {
        using var document = JsonDocument.Parse(json);
        var refs = new List<TwinSourceRef>();
        foreach (var element in document.RootElement.EnumerateArray())
        {
            var commit = element.GetProperty("commit");
            refs.Add(new TwinSourceRef(
                element.GetProperty("kind").GetString() ?? throw new InvalidDataException("source_refs entry without kind."),
                element.GetProperty("ref").GetString() ?? throw new InvalidDataException("source_refs entry without ref."),
                commit.ValueKind == JsonValueKind.Null ? null : commit.GetString()));
        }

        return refs;
    }
}
