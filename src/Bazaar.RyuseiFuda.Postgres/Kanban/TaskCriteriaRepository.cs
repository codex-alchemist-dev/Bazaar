using System.Text.Json;
using System.Text.Json.Nodes;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.Agents.Postgres;
using Bazaar.Server.ColumnSeal;
using Npgsql;

namespace Bazaar.RyuseiFuda.Postgres;

/// <summary>SQL-first access to <c>task_criteria</c> and <c>task_criterion_passes</c> (doc 12, Acceptance contract, PROPOSED). Both tables are append-only.</summary>
public sealed class TaskCriteriaRepository(NpgsqlDataSource dataSource, IColumnSealer sealer)
{
    /// <summary>The seal context of a criterion's body: the criterion id is the row key and the task completes the scope.</summary>
    public static ColumnSealContext BodyContext(Guid criterionId, Guid taskId) =>
        new("task_criteria", "body", criterionId.ToString("D"), "task:" + taskId.ToString("D"));

    private const string _listSql = """
        SELECT c.criterion_id, c.task_id, c.position, c.body_ct, c.body_nonce, c.body_key_id, c.verified_by, c.created_by,
               p.passed_by, p.check_run_id, p.passed_at
        FROM task_criteria c
        LEFT JOIN task_criterion_passes p ON p.criterion_id = c.criterion_id
        WHERE c.task_id = @task_id
        ORDER BY c.position
        """;

    private const string _listForProjectSql = """
        SELECT c.criterion_id, c.task_id, c.position, c.body_ct, c.body_nonce, c.body_key_id, c.verified_by, c.created_by,
               p.passed_by, p.check_run_id, p.passed_at
        FROM task_criteria c
        JOIN tasks t ON t.id = c.task_id
        LEFT JOIN task_criterion_passes p ON p.criterion_id = c.criterion_id
        WHERE t.project_id = @project_id
        ORDER BY t.created_at, c.task_id, c.position
        """;

    private const string _countSql = """
        SELECT count(*), count(p.criterion_id)
        FROM task_criteria c
        LEFT JOIN task_criterion_passes p ON p.criterion_id = c.criterion_id
        WHERE c.task_id = @task_id
        """;

    public Task<IReadOnlyList<AcceptanceCriterion>> ListAsync(Guid taskId, NpgsqlTransaction? tx = null, CancellationToken ct = default) =>
        ReadAsync(_listSql, "task_id", taskId, tx, ct);

    /// <summary>Every criterion of a project's tasks, by task creation then position.</summary>
    public Task<IReadOnlyList<AcceptanceCriterion>> ListForProjectAsync(Guid projectId, CancellationToken ct = default) =>
        ReadAsync(_listForProjectSql, "project_id", projectId, null, ct);

    private async Task<IReadOnlyList<AcceptanceCriterion>> ReadAsync(string sql, string parameter, Guid value, NpgsqlTransaction? tx, CancellationToken ct)
    {
        await using var cmd = KanbanCommands.Create(dataSource, tx, sql);
        cmd.Parameters.AddWithValue(parameter, value);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<AcceptanceCriterion>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var id = reader.GetGuid(0);
            var taskIdRead = reader.GetGuid(1);
            var sealedBody = new SealedColumnValue(reader.GetFieldValue<byte[]>(3), reader.GetFieldValue<byte[]>(4), reader.GetGuid(5));
            var json = System.Text.Encoding.UTF8.GetString(await sealer.OpenAsync(sealedBody, BodyContext(id, taskIdRead), ct).ConfigureAwait(false));
            var body = JsonNode.Parse(json)!.AsObject();
            var passedBy = reader.IsDBNull(8) ? null : reader.GetString(8);
            list.Add(new AcceptanceCriterion(
                id, taskIdRead, reader.GetInt32(2), body["text"]!.GetValue<string>(),
                [.. body["steps"]!.AsArray().Select(step => step!.GetValue<string>())],
                reader.GetString(6) == "reviewer" ? AcceptanceVerifier.Reviewer : AcceptanceVerifier.Gate, reader.GetString(7),
                passedBy is not null, passedBy,
                reader.IsDBNull(9) ? null : reader.GetGuid(9),
                reader.IsDBNull(10) ? null : reader.GetFieldValue<DateTimeOffset>(10)));
        }

        return list;
    }

    /// <summary>The number of criteria and how many of them show a pass, read inside the caller's transaction.</summary>
    public async Task<(int Total, int Passed)> CountAsync(NpgsqlTransaction tx, Guid taskId, CancellationToken ct = default)
    {
        await using var cmd = KanbanCommands.Create(dataSource, tx, _countSql);
        cmd.Parameters.AddWithValue("task_id", taskId);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await reader.ReadAsync(ct).ConfigureAwait(false);
        return ((int)reader.GetInt64(0), (int)reader.GetInt64(1));
    }

    public async Task<int> NextPositionAsync(NpgsqlTransaction tx, Guid taskId, CancellationToken ct = default)
    {
        await using var cmd = KanbanCommands.Create(dataSource, tx, "SELECT COALESCE(max(position) + 1, 0) FROM task_criteria WHERE task_id = @task_id");
        cmd.Parameters.AddWithValue("task_id", taskId);
        return (int)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }

    public async Task<Guid> InsertAsync(NpgsqlTransaction tx, Guid taskId, int position, AcceptanceCriterionSpec spec, string createdBy, CancellationToken ct = default)
    {
        var id = Guid.CreateVersion7();
        var body = new JsonObject { ["text"] = spec.Text, ["steps"] = new JsonArray([.. spec.Steps.Select(step => (JsonNode?)JsonValue.Create(step))]) };
        var sealedBody = await SealedJson.SealAsync(sealer, body.ToJsonString(), BodyContext(id, taskId), ct).ConfigureAwait(false);
        await using var cmd = KanbanCommands.Create(dataSource, tx,
            """
            INSERT INTO task_criteria (criterion_id, task_id, position, body_ct, body_nonce, body_key_id, verified_by, created_by)
            VALUES (@criterion_id, @task_id, @position, @body_ct, @body_nonce, @body_key_id, @verified_by, @created_by)
            """);
        cmd.Parameters.AddWithValue("criterion_id", id);
        cmd.Parameters.AddWithValue("task_id", taskId);
        cmd.Parameters.AddWithValue("position", position);
        SealedJson.AddParameters(cmd.Parameters, "body", sealedBody);
        cmd.Parameters.AddWithValue("verified_by", spec.VerifiedBy == AcceptanceVerifier.Reviewer ? "reviewer" : "gate");
        cmd.Parameters.AddWithValue("created_by", createdBy);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return id;
    }

    /// <summary>Inserts the pass row. Returns false when the criterion already has one (a redelivered verdict).</summary>
    public async Task<bool> InsertPassAsync(NpgsqlTransaction tx, Guid taskId, Guid criterionId, string passedBy, Guid? checkRunId, CancellationToken ct = default)
    {
        await using var cmd = KanbanCommands.Create(dataSource, tx,
            """
            INSERT INTO task_criterion_passes (criterion_id, task_id, passed_by, check_run_id)
            VALUES (@criterion_id, @task_id, @passed_by, @check_run_id)
            ON CONFLICT (criterion_id) DO NOTHING
            """);
        cmd.Parameters.AddWithValue("criterion_id", criterionId);
        cmd.Parameters.AddWithValue("task_id", taskId);
        cmd.Parameters.AddWithValue("passed_by", passedBy);
        cmd.Parameters.AddWithValue("check_run_id", KanbanCommands.Nullable(checkRunId));
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    /// <summary>
    /// True when <c>check_runs</c> holds a row with this id and the verdict <c>pass</c>. A host without the coding store has no such table,
    /// so the answer is false: a verifier pass cannot be backed.
    /// </summary>
    public async Task<bool> IsRecordedPassAsync(NpgsqlTransaction tx, Guid checkRunId, CancellationToken ct = default)
    {
        // Two statements: a single one would fail to parse on a host with no check_runs table.
        await using (var exists = KanbanCommands.Create(dataSource, tx, "SELECT to_regclass('check_runs') IS NOT NULL"))
        {
            if (!(bool)(await exists.ExecuteScalarAsync(ct).ConfigureAwait(false))!)
            {
                return false;
            }
        }

        await using var cmd = KanbanCommands.Create(dataSource, tx, "SELECT EXISTS (SELECT 1 FROM check_runs WHERE id = @id AND verdict = 'pass')");
        cmd.Parameters.AddWithValue("id", checkRunId);
        return (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }
}
