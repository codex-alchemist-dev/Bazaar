namespace Bazaar.Server.CredentialBroker.Rotation;

/// <summary>A GitHub App private key as issued. The PEM is secret, so <see cref="ToString"/> redacts it.</summary>
/// <param name="AppId">The numeric GitHub App id.</param>
/// <param name="PrivateKeyPem">The RSA private key in PEM form. Never log it.</param>
public sealed record IssuedGitHubAppKey(long AppId, string PrivateKeyPem)
{
    /// <summary>Returns the id with the key redacted.</summary>
    public override string ToString() => $"IssuedGitHubAppKey(AppId={AppId}, PrivateKeyPem=[redacted])";
}

/// <summary>One agent's App and the narrow request its test call mints a token for.</summary>
/// <param name="AgentId">The agent that owns the App.</param>
/// <param name="InstallationId">An installation of the App the test call mints for.</param>
/// <param name="Repository">One bare repository name the installation holds.</param>
/// <param name="Permissions">The narrow permissions the test token asks for.</param>
public sealed record GitHubAppRotationSubject(string AgentId, long InstallationId, string Repository, IReadOnlyDictionary<string, string> Permissions);

/// <summary>Lists the Apps to rotate. With no implementation the <c>github-app-key</c> class is not registered.</summary>
public interface IGitHubAppRotationRoster
{
    /// <summary>The Apps that have a stored key and a test installation.</summary>
    Task<IReadOnlyList<GitHubAppRotationSubject>> ListAsync(CancellationToken ct);
}

/// <summary>
/// Creates and revokes App private keys at GitHub (or wherever the operator generates them). Issuing a key does not store it: the
/// rotation class stages it and only stores it after the test call. With no implementation the class is not registered.
/// </summary>
public interface IGitHubAppKeyIssuer
{
    /// <summary>Creates a new private key for the agent's App. The old key keeps working.</summary>
    Task<IssuedGitHubAppKey> IssueAsync(string agentId, CancellationToken ct);

    /// <summary>Revokes a key at the source: the new key of a discarded candidate, or the old key once the new one is stored.</summary>
    Task RevokeAsync(string agentId, IssuedGitHubAppKey key, CancellationToken ct);
}
