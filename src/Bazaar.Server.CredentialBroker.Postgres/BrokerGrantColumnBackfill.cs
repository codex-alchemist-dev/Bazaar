using Bazaar.Server.ColumnSeal.Postgres;

namespace Bazaar.Server.CredentialBroker.Postgres;

/// <summary>
/// The seal backfill specs of the broker's grant and rotation candidate tables, for the operator command <c>storage seal-backfill</c> (doc 63
/// section 9). Listed in the host's distribution manifest under the role <c>column-backfill</c>; it holds no state. Neither table has an append-only
/// trigger, so both use the plain resumable mode.
/// </summary>
public sealed class BrokerGrantColumnBackfill : IColumnBackfillContributor
{
    /// <inheritdoc />
    public IReadOnlyList<ColumnBackfillTable> Tables { get; } =
    [
        new ColumnBackfillTable("broker_agent_grant", [PostgresAgentGrantStore.BackfillSpec]),
        new ColumnBackfillTable("broker_rotation_candidate", [PostgresRotationCandidateLog.BackfillSpec]),
    ];
}
