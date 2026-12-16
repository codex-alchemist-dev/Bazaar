namespace Bazaar.Server.Identity.GitLab;

/// <summary>Base failure for the GitLab token path. Messages never contain tokens.</summary>
public class GitLabTokenException : InvalidOperationException
{
    /// <summary>Creates the exception with a message that names no secret.</summary>
    public GitLabTokenException(string message)
        : base(message)
    {
    }
}

/// <summary>No GitLab token is registered for the agent, or the stored one has expired. The message names no token.</summary>
public sealed class GitLabKeyNotFoundException : GitLabTokenException
{
    /// <summary>Creates the exception for one agent.</summary>
    public GitLabKeyNotFoundException(string agentId)
        : base($"No usable GitLab token is registered for agent '{agentId}'.")
    {
    }
}

/// <summary>A requested project falls outside the agent's lease scope, or the lease has no GitLab projects.</summary>
public sealed class GitLabScopeException : GitLabTokenException
{
    /// <summary>Creates the exception.</summary>
    public GitLabScopeException(string message)
        : base(message)
    {
    }
}
