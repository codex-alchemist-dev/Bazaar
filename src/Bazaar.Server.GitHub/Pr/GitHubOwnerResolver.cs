
namespace Bazaar.Server.GitHub.Pr;

/// <summary>
/// The company owner's principal id, resolved without a setting (doc 21, Owner membership of PR and issue GCs). A module-local port, so
/// the GitHub module binds to no identity or setup module.
/// </summary>
public interface IGitHubOwnerResolver
{
    /// <summary>The owner's principal id, or null when no owner exists yet (a fresh install before first run).</summary>
    Task<Guid?> GetOwnerPrincipalIdAsync(CancellationToken cancellationToken);
}
