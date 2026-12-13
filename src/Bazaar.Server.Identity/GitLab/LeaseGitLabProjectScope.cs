using Bazaar.Server.Identity.Leases;

namespace Bazaar.Server.Identity.GitLab;

/// <summary>
/// Returns the GitLab projects an agent's lease allows. A project is allowed when the agent holds an active credential lease whose scope
/// is <c>gitlab:repo:&lt;full project path&gt;</c> (groups included, as in <c>gitlab:repo:group/sub/project</c>). Those leases are
/// issued through <c>RequestAccess</c>, so the tier policy and the owner approval already ran.
/// </summary>
public sealed class LeaseGitLabProjectScope(ICredentialLeaseStore leases, TimeProvider time)
{
    /// <summary>The lease scope prefix that names one project.</summary>
    public const string ProjectScopePrefix = "gitlab:repo:";

    private readonly ICredentialLeaseStore _leases = leases ?? throw new ArgumentNullException(nameof(leases));
    private readonly TimeProvider _time = time ?? throw new ArgumentNullException(nameof(time));

    /// <summary>Returns the full project paths the agent's lease allows. An empty list allows nothing.</summary>
    public async ValueTask<IReadOnlyList<string>> GetAllowedProjectsAsync(string agentId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(agentId))
        {
            return [];
        }

        var now = _time.GetUtcNow();
        var active = await _leases.ListActiveAsync(agentId, cancellationToken).ConfigureAwait(false);
        var paths = new List<string>();
        foreach (var lease in active)
        {
            if (!lease.IsActive(now) || !lease.Scope.StartsWith(ProjectScopePrefix, StringComparison.Ordinal))
            {
                continue;
            }

            var path = lease.Scope[ProjectScopePrefix.Length..];
            if (path.Length > 0 && !paths.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                paths.Add(path);
            }
        }

        return paths;
    }
}
