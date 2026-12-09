using System.Text.RegularExpressions;
using Bazaar.Secrets;
using Bazaar.Server.Identity;
using Bazaar.Server.Identity.GitHubApp;

namespace Bazaar.Server.CredentialBroker;

/// <summary>The built <see cref="BrokerLeaseKind.GitHubRepositoryToken"/> kind: an installation token narrowed to one repository.</summary>
internal sealed partial class GitHubRepositoryLeaseKindHandler(IGitHubAppTokenPort tokens) : IBrokerLeaseKindHandler
{
    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,100}$", RegexOptions.CultureInvariant)]
    private static partial Regex RepositoryName();

    /// <inheritdoc />
    public BrokerLeaseKind Kind => BrokerLeaseKind.GitHubRepositoryToken;

    /// <inheritdoc />
    public string ScopePrefix => "gh-repo:";

    /// <inheritdoc />
    public BrokerKindRefusal? ValidateRequest(BrokerLeaseRequest request)
    {
        var repositories = request.Repositories;
        if (repositories is null || repositories.Count == 0)
        {
            return new(BrokerRefusal.RepositoryNotSingle, "name exactly one repository");
        }

        if (repositories.Count > 1)
        {
            return new(BrokerRefusal.MultipleRepositories, "a lease covers exactly one repository");
        }

        var name = repositories[0];
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || !RepositoryName().IsMatch(name))
        {
            return new(BrokerRefusal.RepositoryNotSingle, "the repository must be one bare name, with no wildcard or owner");
        }

        if (request.Permissions is null || request.Permissions.Count == 0)
        {
            return new(BrokerRefusal.Malformed, "name the permissions; an empty set would mean everything");
        }

        return null;
    }

    /// <inheritdoc />
    public BrokerKindRefusal? ValidateAgainstGrant(BrokerLeaseRequest request, AgentGrant grant)
    {
        if (grant.CredentialKind != CredentialKind.AppKey)
        {
            return new(BrokerRefusal.ExceedsGrant, "the grant is not a GitHub App credential");
        }

        if (!grant.Repositories.Contains(request.Repositories[0], StringComparer.OrdinalIgnoreCase))
        {
            return new(BrokerRefusal.ExceedsGrant, "the repository is not in the agent's grant");
        }

        foreach (var (permission, level) in request.Permissions)
        {
            if (!grant.Permissions.TryGetValue(permission, out var allowed) || Rank(level) is not { } asked || Rank(allowed) is not { } ceiling || asked > ceiling)
            {
                return new(BrokerRefusal.ExceedsGrant, "a permission is beyond the agent's grant");
            }
        }

        return null;
    }

    /// <inheritdoc />
    public async Task<BrokerMintResult> MintAsync(BrokerMintContext context, CancellationToken ct = default)
    {
        var repository = context.Request.Repositories[0];
        var minted = await tokens.MintInstallationTokenAsync(context.Request.AgentId, context.Grant.InstallationId, [repository], context.Request.Permissions, context.Ttl, ct).ConfigureAwait(false);
        return new BrokerMintResult(repository, SecretValue.FromText(minted.Token), minted.ExpiresAt);
    }

    private static int? Rank(string level) => level.ToLowerInvariant() switch
    {
        "read" => 1,
        "write" => 2,
        "admin" => 3,
        _ => null,
    };
}
