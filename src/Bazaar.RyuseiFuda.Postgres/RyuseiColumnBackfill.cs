using Bazaar.Server.ColumnSeal.Postgres;
namespace Bazaar.RyuseiFuda.Postgres;

/// <summary>
/// The seal backfill specs of the Orrery and Kanban tables, for the operator command <c>storage seal-backfill</c> (doc 63 section 9). Listed in the host's
/// distribution manifest under the role <c>column-backfill</c>; it holds no state.
/// </summary>
public sealed class RyuseiColumnBackfill : IColumnBackfillContributor
{
    /// <inheritdoc />
    public IReadOnlyList<ColumnBackfillTable> Tables { get; } = [
        new ColumnBackfillTable("ryusei_trigger", [RyuseiTriggerRepository.BackfillSpec]),
        new ColumnBackfillTable("ryusei_fire", [RyuseiFireRepository.BackfillSpec]),
        new ColumnBackfillTable("task_events", [TaskEventRepository.BackfillSpec]),
    ];
}
