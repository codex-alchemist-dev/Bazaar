using Bazaar.Server.ColumnSeal.Postgres;
namespace Bazaar.Server.Souls.Postgres;

/// <summary>
/// The seal backfill specs of the souls tables, for the operator command <c>storage seal-backfill</c> (doc 63 section 9). Listed in the host's
/// distribution manifest under the role <c>column-backfill</c>; it holds no state.
/// </summary>
public sealed class SoulsColumnBackfill : IColumnBackfillContributor
{
    /// <inheritdoc />
    public IReadOnlyList<ColumnBackfillTable> Tables { get; } = [new ColumnBackfillTable("soul_versions", [SoulVersioningService.BackfillSpec])];
}
