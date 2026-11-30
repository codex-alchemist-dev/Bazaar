using Bazaar.Server.Gc.Edit;
using Npgsql;

namespace Bazaar.Server.Agents.Postgres;

/// <summary>
/// Tells the GC edit path that an agent has already acted on a message (docs/design/01, Edits: "source edited after use"). A
/// message counts as acted on when an inbox item that points at it (a mention, a DM wake or a digest row) has been claimed or
/// finished; a row that is still pending has not been used yet.
/// </summary>
public sealed class InboxMessageUseSource(NpgsqlDataSource dataSource) : IGcMessageUseSource
{
    private const string _sql = """
        SELECT EXISTS (
            SELECT 1 FROM inbox_item
            WHERE gc_id = $1 AND gc_seq = $2 AND state IN ('claimed', 'done'))
        """;

    /// <inheritdoc />
    public async Task<bool> WasActedOnAsync(Guid gcId, Guid messageId, long firstSeq, CancellationToken ct)
    {
        if (firstSeq <= 0)
            return false;

        await using var cmd = dataSource.CreateCommand(_sql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gcId });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = firstSeq });
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is true;
    }
}
