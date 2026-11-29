using Bazaar.Server.GitHub.Pr;
using Npgsql;

namespace Bazaar.Server.GitHub.Postgres.Pr;

/// <summary>The lookup over <c>github_pr</c>. Only registered PRs match; an unknown PR is simply not found.</summary>
public sealed class PgGitHubPrLookup(NpgsqlDataSource dataSource) : IGitHubPrLookup
{
    public async Task<GitHubPrMatch?> FindOpenAsync(string repoNodeId, IReadOnlyList<int> numbers, string? headSha, string? headRef, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(repoNodeId);
        ArgumentNullException.ThrowIfNull(numbers);

        if (numbers.Count > 0)
        {
            await using var byNumber = dataSource.CreateCommand(
                "SELECT pr_node_id, number, author_login FROM github_pr WHERE repo_node_id = @repo AND state = 'open' AND number = ANY(@numbers) ORDER BY number LIMIT 1");
            byNumber.Parameters.AddWithValue("repo", repoNodeId);
            byNumber.Parameters.AddWithValue("numbers", numbers.ToArray());
            if (await ReadAsync(byNumber, cancellationToken).ConfigureAwait(false) is { } found)
                return found;
        }

        if (!string.IsNullOrEmpty(headSha))
        {
            await using var bySha = dataSource.CreateCommand(
                "SELECT pr_node_id, number, author_login FROM github_pr WHERE repo_node_id = @repo AND state = 'open' AND head_sha = @sha ORDER BY number LIMIT 1");
            bySha.Parameters.AddWithValue("repo", repoNodeId);
            bySha.Parameters.AddWithValue("sha", headSha.ToLowerInvariant());
            if (await ReadAsync(bySha, cancellationToken).ConfigureAwait(false) is { } bySha1)
                return bySha1;
        }

        if (string.IsNullOrEmpty(headRef))
            return null;
        await using var byRef = dataSource.CreateCommand(
            "SELECT pr_node_id, number, author_login FROM github_pr WHERE repo_node_id = @repo AND state = 'open' AND head_ref = @ref ORDER BY number LIMIT 1");
        byRef.Parameters.AddWithValue("repo", repoNodeId);
        byRef.Parameters.AddWithValue("ref", headRef);
        return await ReadAsync(byRef, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<GitHubPrMatch?> ReadAsync(NpgsqlCommand cmd, CancellationToken ct)
    {
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false)
            ? new GitHubPrMatch(reader.GetString(0), reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetString(2))
            : null;
    }
}
