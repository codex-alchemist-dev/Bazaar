using Bazaar.Server.GitHub.Auth;
using Bazaar.Server.IssueFiler;
using Bazaar.Server.IssueFiler.Sinks.GitHub;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Host.Composition;

/// <summary>
/// Binds the issue filer's GitHub sink to <see cref="IGitHubTokenProvider"/> (doc 21, doc 70 section 4). The App installation and the
/// service principal it acts as are operator settings; until both are set the call throws and the sink reports <c>token_unavailable</c>,
/// so nothing leaves. The module never holds a key. The token only grants issue writes on the one destination repository.
/// </summary>
internal sealed class IssueFilerGitHubTokenSource(IGitHubTokenProvider tokens, IOptions<IssueFilerOptions> options) : IIssueGitHubTokenSource
{
    private static readonly IReadOnlyDictionary<string, string> _permissions =
        new Dictionary<string, string> { ["issues"] = "write", ["metadata"] = "read" };

    public async ValueTask<string> GetTokenAsync(string destination, CancellationToken ct)
    {
        var settings = options.Value;
        if (settings.GitHubInstallationId <= 0 || string.IsNullOrWhiteSpace(settings.GitHubActAs))
        {
            throw new InvalidOperationException("The issue filer's GitHub App identity is not configured.");
        }

        var slash = destination.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 0 || slash == destination.Length - 1)
        {
            throw new InvalidOperationException("The destination is not owner/name.");
        }

        var token = await tokens.GetTokenAsync(
            new GitHubTokenScope(settings.GitHubInstallationId, [], _permissions, settings.GitHubActAs, [destination[(slash + 1)..]]),
            ct).ConfigureAwait(false);
        return token.Value;
    }
}
