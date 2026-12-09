using Bazaar.Server.ColumnSeal.Postgres;

namespace Bazaar.Server.OwnerRecovery.Postgres;

/// <summary>
/// The seal backfill specs of the owner recovery tables, for the operator command <c>storage seal-backfill</c> (doc 63 section 9). Listed in the host's
/// distribution manifest under the role <c>column-backfill</c>; it holds no state.
/// </summary>
public sealed class OwnerRecoveryColumnBackfill : IColumnBackfillContributor
{
    /// <inheritdoc />
    public IReadOnlyList<ColumnBackfillTable> Tables { get; } = [
        new ColumnBackfillTable("owner_recovery_event", [PostgresRecoveryCaseStore.PayloadBackfillSpec]),
    ];
}
