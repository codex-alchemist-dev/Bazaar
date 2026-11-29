using Bazaar.Contracts.Gc;
using Bazaar.Server.GitHub.Events;
using Bazaar.Server.GitHub.Ingress;
using Npgsql;

namespace Bazaar.Server.GitHub.Postgres.Ingress;

/// <summary>
/// Postgres directory. A PR GC comes from <c>github_pr.gc_id</c> (this module's own table); the Inbox GC is the configured
/// <see cref="GitHubIngressOptions.InboxGcId"/>; an issue GC comes from <c>github_issue.gc_id</c>. An agent comes from
/// <c>github_app.account_login</c>.
/// </summary>
public sealed class PgGitHubGcDirectory(NpgsqlDataSource dataSource, GitHubIngressOptions options) : IGitHubGcDirectory
{
    public async Task<Guid?> ResolveGcAsync(GcTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        switch (target.Kind)
        {
            case GcTargetKind.Inbox:
                return options.InboxGcId;
            case GcTargetKind.PullRequest when target.NodeId is not null:
                await using (var cmd = dataSource.CreateCommand("SELECT gc_id FROM github_pr WHERE pr_node_id = @id"))
                {
                    cmd.Parameters.AddWithValue("id", target.NodeId);
                    return await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid?;
                }

            case GcTargetKind.Issue when target.NodeId is not null:
                await using (var cmd = dataSource.CreateCommand("SELECT gc_id FROM github_issue WHERE issue_node_id = @id"))
                {
                    cmd.Parameters.AddWithValue("id", target.NodeId);
                    return await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid?;
                }

            default:
                return null;
        }
    }

    public async Task<Guid?> ResolveAgentAsync(string login, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(login);
        await using var cmd = dataSource.CreateCommand(
            "SELECT agent_id FROM github_app WHERE lower(account_login) = lower(@login) AND status = 'active' LIMIT 1");
        cmd.Parameters.AddWithValue("login", login);
        return await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid?;
    }
}
