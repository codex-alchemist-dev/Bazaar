using Bazaar.Server.GitHub.Pr;
using Npgsql;

namespace Bazaar.Server.GitHub.Postgres.Pr;

/// <summary>
/// Postgres <see cref="IGitHubPrRowStore"/> over <c>github_pr</c>: one transaction per event. The insert has no conflict target, because
/// <c>gc_id</c> is unique too and a concurrent insert of the same PR can otherwise trip that index instead of the key.
/// </summary>
public sealed class PgGitHubPrRowStore(NpgsqlDataSource dataSource) : IGitHubPrRowStore
{
    private const string _insert = """
        INSERT INTO github_pr (pr_node_id, repo_node_id, number, gc_id, head_sha, head_ref, base_ref, state, draft, updated_at, title, author_login, repo_full_name, merged_at)
        VALUES (@node, @repo, @number, @gc, @head, @headref, @base, COALESCE(@state, 'open'), COALESCE(@draft, false), @updated, @title, @author, @fullname, @merged)
        ON CONFLICT DO NOTHING
        """;

    private const string _update = """
        UPDATE github_pr SET
            title = COALESCE(@title, title),
            state = COALESCE(@state, state),
            draft = COALESCE(@draft, draft),
            head_sha = COALESCE(@head, head_sha),
            head_ref = COALESCE(@headref, head_ref),
            base_ref = COALESCE(@base, base_ref),
            author_login = COALESCE(author_login, @author),
            repo_full_name = COALESCE(repo_full_name, @fullname),
            merged_at = COALESCE(merged_at, @merged),
            updated_at = @updated
        WHERE pr_node_id = @node
        """;

    /// <inheritdoc />
    public async Task<Guid?> FindGcIdAsync(string prNodeId, CancellationToken cancellationToken)
    {
        await using var cmd = dataSource.CreateCommand("SELECT gc_id FROM github_pr WHERE pr_node_id = @node");
        cmd.Parameters.AddWithValue("node", prNodeId);
        return await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid?;
    }

    /// <inheritdoc />
    public async Task<GitHubPrRowResult?> UpsertAsync(string prNodeId, GitHubPrRow? insert, Func<GitHubPrRowState, GitHubPrRow?> update, CancellationToken cancellationToken)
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
        string? lastHead;
        DateTimeOffset? lastMerged;
        await using (var select = new NpgsqlCommand("SELECT gc_id, updated_at, head_sha, merged_at FROM github_pr WHERE pr_node_id = @node FOR UPDATE", conn, tx))
        {
            select.Parameters.AddWithValue("node", prNodeId);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                return null;
            rowGc = reader.GetGuid(0);
            lastApplied = reader.GetFieldValue<DateTimeOffset>(1);
            lastHead = reader.IsDBNull(2) ? null : reader.GetString(2).Trim();
            lastMerged = reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3);
        }

        var updated = false;
        if (!inserted && update(new GitHubPrRowState(rowGc, lastApplied, lastHead, lastMerged)) is { } next)
        {
            await using var cmd = new NpgsqlCommand(_update, conn, tx);
            Bind(cmd, next);
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            updated = true;
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new GitHubPrRowResult(rowGc, inserted, updated);
    }

    private static void Bind(NpgsqlCommand cmd, GitHubPrRow row)
    {
        cmd.Parameters.AddWithValue("node", row.PrNodeId);
        cmd.Parameters.AddWithValue("repo", row.RepoNodeId);
        cmd.Parameters.AddWithValue("number", row.Number);
        cmd.Parameters.AddWithValue("gc", row.GcId);
        cmd.Parameters.AddWithValue("head", (object?)row.HeadSha ?? DBNull.Value);
        cmd.Parameters.AddWithValue("headref", (object?)row.HeadRef ?? DBNull.Value);
        cmd.Parameters.AddWithValue("base", (object?)row.BaseRef ?? DBNull.Value);
        cmd.Parameters.AddWithValue("state", (object?)row.State ?? DBNull.Value);
        cmd.Parameters.AddWithValue("draft", (object?)row.Draft ?? DBNull.Value);
        cmd.Parameters.AddWithValue("updated", row.UpdatedAt);
        cmd.Parameters.AddWithValue("title", (object?)row.Title ?? DBNull.Value);
        cmd.Parameters.AddWithValue("author", (object?)row.AuthorLogin ?? DBNull.Value);
        cmd.Parameters.AddWithValue("fullname", (object?)row.RepoFullName ?? DBNull.Value);
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset?>("merged", row.MergedAt) { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.TimestampTz });
    }
}
