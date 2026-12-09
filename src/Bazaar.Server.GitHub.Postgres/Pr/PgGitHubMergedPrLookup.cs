using Bazaar.Server.Git;
using Bazaar.Server.GitHub.Pr;
using Npgsql;

namespace Bazaar.Server.GitHub.Postgres.Pr;

/// <summary>The merged-PR lookup over <c>github_pr.repo_full_name</c> and <c>number</c>. A PR with no <c>merged_at</c> is not found.</summary>
public sealed class PgGitHubMergedPrLookup(NpgsqlDataSource dataSource) : IGitHubMergedPrLookup
{
    /// <inheritdoc />
    public async Task<ForgeMergedPr?> FindMergedAsync(string repoFullName, int number, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(repoFullName);
        await using var cmd = dataSource.CreateCommand(
            "SELECT merged_at, author_login FROM github_pr WHERE repo_full_name = @repo AND number = @number AND merged_at IS NOT NULL ORDER BY merged_at LIMIT 1");
        cmd.Parameters.AddWithValue("repo", repoFullName);
        cmd.Parameters.AddWithValue("number", number);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new ForgeMergedPr(reader.GetFieldValue<DateTimeOffset>(0), reader.IsDBNull(1) ? null : reader.GetString(1))
            : null;
    }
}
