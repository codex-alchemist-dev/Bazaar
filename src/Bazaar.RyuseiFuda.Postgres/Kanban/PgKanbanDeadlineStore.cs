using System.Globalization;
using System.Text.Json.Nodes;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.Server.ColumnSeal;
using Npgsql;

namespace Bazaar.RyuseiFuda.Postgres;

/// <summary>
/// The Postgres <see cref="IKanbanDeadlineStore"/> (doc 12, WP11). Each candidate is handled in its own transaction: it locks the
/// task row with <c>SELECT ... FOR UPDATE</c>, re-checks the due-passed condition and the absence of a matching event in a new
/// statement (which sees any event a concurrent scanner committed while this one waited), and only then appends the event.
/// </summary>
public sealed class PgKanbanDeadlineStore(NpgsqlDataSource dataSource, IColumnSealer sealer) : IKanbanDeadlineStore
{
    private readonly TaskDeadlineRepository _deadlines = new(dataSource);
    private readonly TaskRepository _tasks = new(dataSource);
    private readonly TaskEventRepository _events = new(dataSource, sealer);

    /// <inheritdoc />
    public Task<IReadOnlyList<Guid>> ListCandidatesAsync(int batchSize, CancellationToken ct) =>
        _deadlines.ListCandidatesAsync(batchSize, ct);

    /// <inheritdoc />
    public async Task<bool> EmitDuePassedIfStillDueAsync(Guid taskId, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        // Lock the row first. The task may have moved to Done or changed its due time since the candidate read.
        if (await _tasks.GetForUpdateAsync(tx, taskId, ct).ConfigureAwait(false) is null)
        {
            return false;
        }

        if (await _deadlines.GetUnnotifiedDueAtAsync(tx, taskId, ct).ConfigureAwait(false) is not { } dueAt)
        {
            return false;
        }

        var payload = new JsonObject { ["due_at"] = dueAt.ToString("O", CultureInfo.InvariantCulture) };
        await _events.AppendAsync(tx, new NewTaskEvent(taskId, TaskEventKinds.DuePassed, TaskActor.SystemActor.ToText(),
            payload.ToJsonString()), ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return true;
    }
}
