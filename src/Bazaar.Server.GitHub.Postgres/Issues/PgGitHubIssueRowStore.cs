using Bazaar.Server.GitHub.Issues;
using Npgsql;

namespace Bazaar.Server.GitHub.Postgres.Issues;

/// <summary>
/// Postgres <see cref="IGitHubIssueRowStore"/> over <c>github_issue</c>: one transaction per event. The insert has no conflict target, because
/// <c>gc_id</c> is unique too and a concurrent insert of the same issue can otherwise trip that index instead of the key.
/// </summary>
public sealed class PgGitHubIssueRowStore(NpgsqlDataSource dataSource) : IGitHubIssueRowStore
{
    private const string _insert = """
        INSERT INTO github_issue (issue_node_id, repo_node_id, number, gc_id, state, title, author_login, updated_at)
        VALUES (@node, @repo, @number, @gc, COALESCE(@state, 'open'), @title, @author, @updated)
        ON CONFLICT DO NOTHING
        """;

    private const string _update = """
        UPDATE github_issue SET
            title = COALESCE(@title, title),
            state = COALESCE(@state, state),
            author_login = COALESCE(author_login, @author),
            updated_at = @updated
        WHERE issue_node_id = @node
        """;

    /// <inheritdoc />
    public async Task<Guid?> FindGcIdAsync(string issueNodeId, CancellationToken cancellationToken)
    {
        await using var cmd = dataSource.CreateCommand("SELECT gc_id FROM github_issue WHERE issue_node_id = @node");
        cmd.Parameters.AddWithValue("node", issueNodeId);
        return await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid?;
    }

    /// <inheritdoc />
    public async Task<GitHubIssueRowResult?> UpsertAsync(string issueNodeId, GitHubIssueRow? insert, Func<GitHubIssueRowState, GitHubIssueRow?> update, CancellationToken cancellationToken)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var inserted = false;
        if (insert is { } row)
        {
            await using var cmd = new NpgsqlCommand(_insert, conn, tx);
            Bind(cmd, row);
            inserted = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
        }

        Guid rowGc;
        DateTimeOffset lastApplied;
        await using (var select = new NpgsqlCommand("SELECT gc_id, updated_at FROM github_issue WHERE issue_node_id = @node FOR UPDATE", conn, tx))
        {
            select.Parameters.AddWithValue("node", issueNodeId);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                return null;
            rowGc = reader.GetGuid(0);
            lastApplied = reader.GetFieldValue<DateTimeOffset>(1);
        }

        var updated = false;
        if (!inserted && update(new GitHubIssueRowState(rowGc, lastApplied)) is { } next)
        {
            await using var cmd = new NpgsqlCommand(_update, conn, tx);
            Bind(cmd, next);
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            updated = true;
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new GitHubIssueRowResult(rowGc, inserted, updated);
    }

    private static void Bind(NpgsqlCommand cmd, GitHubIssueRow row)
    {
        cmd.Parameters.AddWithValue("node", row.IssueNodeId);
        cmd.Parameters.AddWithValue("repo", row.RepoNodeId);
        cmd.Parameters.AddWithValue("number", row.Number);
        cmd.Parameters.AddWithValue("gc", row.GcId);
        cmd.Parameters.AddWithValue("state", (object?)row.State ?? DBNull.Value);
        cmd.Parameters.AddWithValue("updated", row.UpdatedAt);
        cmd.Parameters.AddWithValue("title", (object?)row.Title ?? DBNull.Value);
        cmd.Parameters.AddWithValue("author", (object?)row.AuthorLogin ?? DBNull.Value);
    }
}
