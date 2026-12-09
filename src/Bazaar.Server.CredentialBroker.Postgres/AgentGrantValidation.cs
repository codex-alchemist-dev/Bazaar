using Bazaar.Server.Identity;

namespace Bazaar.Server.CredentialBroker.Postgres;

/// <summary>
/// The rules a grant must meet before the writer stores it, as one pure function. The grant route uses it to refuse a bad request
/// before an approval is filed, with exactly the checks <see cref="IAgentGrantAdmin.GrantAsync"/> applies.
/// </summary>
public static class AgentGrantValidation
{
    private static readonly string[] _levels = ["read", "write", "admin"];

    /// <summary>Throws <see cref="ArgumentException"/> for an owner-class or unknown kind, a negative installation, a bad repository or a bad permission level.</summary>
    public static void Check(AgentGrant grant)
    {
        ArgumentNullException.ThrowIfNull(grant);
        if (grant.CredentialKind == CredentialKind.Owner)
        {
            throw new ArgumentException("An owner-class credential is never granted to an agent.", nameof(grant));
        }

        if (!Enum.IsDefined(grant.CredentialKind))
        {
            throw new ArgumentException("Unknown credential kind.", nameof(grant));
        }

        if (grant.InstallationId < 0)
        {
            throw new ArgumentException("The installation id cannot be negative.", nameof(grant));
        }

        ArgumentNullException.ThrowIfNull(grant.Repositories);
        ArgumentNullException.ThrowIfNull(grant.Permissions);
        foreach (var repo in grant.Repositories)
        {
            if (string.IsNullOrWhiteSpace(repo) || repo.Contains('/', StringComparison.Ordinal))
            {
                throw new ArgumentException("Repositories are bare names (no owner, no slash).", nameof(grant));
            }
        }

        foreach (var (name, level) in grant.Permissions)
        {
            if (string.IsNullOrWhiteSpace(name) || Array.IndexOf(_levels, level) < 0)
            {
                throw new ArgumentException("A permission level is read, write or admin.", nameof(grant));
            }
        }
    }
}
