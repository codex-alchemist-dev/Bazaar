using Npgsql;

namespace Bazaar.Server.CodingReview.Sources.Postgres;

/// <summary>
/// <see cref="IReviewCardLookup"/> over <c>tasks</c> and <c>task_links</c> (doc 12). Read-only. A card is found by the <c>commit</c> link of
/// the head commit (the card-links module writes one per agent commit; a stored link may hold a shorter id than the review is given, so a
/// prefix either way matches), else by the <c>pr</c> link holding the PR number.
/// </summary>
public sealed class PgReviewCardLookup(NpgsqlDataSource dataSource) : IReviewCardLookup
{
    internal const string Sql =
        "SELECT t.id, t.title, t.origin_gc_id, t.origin_message_id, t.owner_agent_id FROM tasks t " +
        "WHERE EXISTS (SELECT 1 FROM task_links l WHERE l.task_id = t.id AND (" +
        "(l.kind = 'commit' AND (l.ref = $1 OR (length(l.ref) >= 7 AND $1 LIKE l.ref || '%'))) OR (l.kind = 'pr' AND l.ref = $2))) " +
        "ORDER BY (EXISTS (SELECT 1 FROM task_links c WHERE c.task_id = t.id AND c.kind = 'commit' AND c.ref = $1)) DESC, t.updated_at DESC LIMIT 1";

    /// <inheritdoc />
    public async Task<ReviewCard?> FindAsync(string headCommit, int pullRequestNumber, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(headCommit);
        await using var cmd = dataSource.CreateCommand(Sql);
        cmd.Parameters.AddWithValue(headCommit.ToLowerInvariant());
        cmd.Parameters.AddWithValue(pullRequestNumber.ToString(System.Globalization.CultureInfo.InvariantCulture));
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new ReviewCard(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.IsDBNull(3) ? null : reader.GetGuid(3), reader.IsDBNull(4) ? null : reader.GetGuid(4));
    }
}
