namespace Bazaar.Server.Git.GitLab;

/// <summary>
/// An ambient agent for the GitLab calls made inside it. The token is the one stored for that agent and served only for projects in its
/// lease (doc 14), so a lease with no open agent scope is refused (fail closed). The scope carries an agent id, never a token.
/// </summary>
public static class GitLabAgentScope
{
    private static readonly AsyncLocal<string?> _current = new();

    /// <summary>The agent id of the innermost scope on this async flow, or null when none is open.</summary>
    public static string? Current => _current.Value;

    /// <summary>Opens a scope for <paramref name="agentId"/>. A null or blank id opens none. Dispose restores the outer scope.</summary>
    public static IDisposable Use(string? agentId)
    {
        var previous = _current.Value;
        if (!string.IsNullOrWhiteSpace(agentId))
        {
            _current.Value = agentId;
        }

        return new Restore(previous);
    }

    private sealed class Restore(string? previous) : IDisposable
    {
        public void Dispose() => _current.Value = previous;
    }
}
