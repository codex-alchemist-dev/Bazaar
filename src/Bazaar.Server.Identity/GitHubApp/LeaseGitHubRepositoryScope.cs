using Bazaar.Server.Identity.Leases;

namespace Bazaar.Server.Identity.GitHubApp;

/// <summary>
/// Lease-backed <see cref="IGitHubLeaseScope"/> (doc 14, "GitHub Apps": each token is narrowed to the repositories of one lease).
/// A repository is allowed when the agent holds an active credential lease whose scope is <c>github:repo:&lt;bare name&gt;</c>. Those
/// leases are issued through <c>RequestAccess</c>, so the tier policy and the owner approval already ran. Revoked and expired leases
/// count for nothing, and an agent with no such lease gets an empty list, which makes the minter refuse.
/// </summary>
public sealed class LeaseGitHubRepositoryScope(ICredentialLeaseStore leases, TimeProvider time) : IGitHubLeaseScope
{
    /// <summary>The lease scope prefix that names one repository.</summary>
    public const string RepositoryScopePrefix = "github:repo:";

    private readonly ICredentialLeaseStore _leases = leases ?? throw new ArgumentNullException(nameof(leases));
    private readonly TimeProvider _time = time ?? throw new ArgumentNullException(nameof(time));

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<string>> GetAllowedRepositoriesAsync(string agentId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(agentId))
        {
            return [];
        }

        var now = _time.GetUtcNow();
        var active = await _leases.ListActiveAsync(agentId, cancellationToken).ConfigureAwait(false);
        var names = new List<string>();
        foreach (var lease in active)
        {
            if (!lease.IsActive(now) || !lease.Scope.StartsWith(RepositoryScopePrefix, StringComparison.Ordinal))
            {
                continue;
            }

            var name = lease.Scope[RepositoryScopePrefix.Length..];
            if (name.Length > 0 && !names.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                names.Add(name);
            }
        }

        return names;
    }
}
