using Bazaar.Server.ColumnSeal.Postgres;
namespace Bazaar.Server.Agents.Postgres;

/// <summary>
/// The seal backfill specs of the agent turns tables, for the operator command <c>storage seal-backfill</c> (doc 63 section 9). Listed in the host's
/// distribution manifest under the role <c>column-backfill</c>; it holds no state.
/// </summary>
public sealed class AgentTurnColumnBackfill : IColumnBackfillContributor
{
    /// <inheritdoc />
    public IReadOnlyList<ColumnBackfillTable> Tables { get; } = [
        new ColumnBackfillTable("turn_step", [TurnStepRepository.BackfillSpec]),
        new ColumnBackfillTable("turn", [TurnRepository.BackfillSpec]),
    ];
}
